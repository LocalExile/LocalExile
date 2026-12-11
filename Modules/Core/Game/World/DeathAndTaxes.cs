using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class DeathAndTaxes
{
    internal const string Area = "MapWorldsNecropolisUnique";
    const string Objects = "Metadata/Terrain/EndGame/MapDeathAndTaxes/Objects/";
    const string BossSpawner = Objects + "BossSpawner";
    const string PortalModel = "Metadata/Monsters/Axis/Piety/PietyPortal/red_transform.ao";
    const string Avatar = "Metadata/Monsters/Skeletons/SkeletonBossMapWest";
    const string Collector = "Metadata/Monsters/AnimatedItem/AnimatedWeaponWest";
    const string StateKey = "DeathAndTaxes.state";
    // BossSpawner.ot deserialized component order (Positioned, BaseEvents, Animated, Transitionable, Preload).
    static readonly string[] PortalComponents = ["Positioned", "BaseEvents", "Animated", "Transitionable", "Preload"];
    static readonly Store<InstanceState, Encounter> Encounters = new();

    internal sealed record Stage(PlacedTileObject Portal, PlacedTileObject[] Packs);
    sealed class Encounter(Stage[] stages)
    {
        public readonly Stage[] Stages = stages;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<Player> HydratedPlayers = new(ReferenceEqualityComparer.Instance);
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

    sealed record SavedState(bool Presented, bool Complete, int Index, uint Boss, uint Travelling,
        uint[] PortalIds, bool[] PortalLocked, uint[] Collectors);

    /// <summary>Registers <c>MapDeathAndTaxes/Objects/BossSpawner</c> (absent from <c>object_types</c>) so all four
    /// stages render their non-blocking <c>red_transform.ao</c> portals.</summary>
    public static void Register(string owner) =>
        ObjectTypes.RegisterOverlay(owner, new ObjectTypes.TypeOverlay(
            BossSpawner, PortalComponents, TransitionStates: 2, ObjectSize: 6, Blocking: false, Model: PortalModel));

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

    static Encounter? GetEncounter(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance
            || Markers(player.Layout.Level?.RoomObjects) is not { } stages) return null;
        return Encounters.GetValue(instance, inst =>
        {
            var encounter = new Encounter(stages);
            Hydrate(inst, encounter);
            return encounter;
        });
    }

    static void Hydrate(InstanceState instance, Encounter encounter)
    {
        if (!instance.ContentState.TryGetValue(StateKey, out var json)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedState>(json);
            if (saved is null) return;
            encounter.Presented = saved.Presented;
            encounter.Complete = saved.Complete;
            encounter.Index = Math.Clamp(saved.Index, 0, encounter.Stages.Length - 1);
            encounter.Boss = saved.Boss;
            encounter.Travelling = saved.Travelling;
            encounter.Collectors.Clear();
            encounter.Collectors.AddRange(saved.Collectors);
            for (int i = 0; i < encounter.Stages.Length && i < saved.PortalIds.Length && i < saved.PortalLocked.Length; i++)
            {
                if (saved.PortalIds[i] == 0) continue;
                var marker = encounter.Stages[i].Portal;
                encounter.Portals[i] = CampaignBossHelpers.RestoreGate(instance, saved.PortalIds[i], BossSpawner,
                    new(BossSpawner, marker.Model, marker.X, marker.Y, marker.Rotation, marker.Z, marker.Code),
                    locked: saved.PortalLocked[i], lockedState: 2, unlockedState: 1);
            }
        }
        catch (JsonException) { }
    }

    static void Save(InstanceState instance, Encounter encounter)
    {
        var saved = new SavedState(encounter.Presented, encounter.Complete, encounter.Index, encounter.Boss, encounter.Travelling,
            [.. encounter.Portals.Select(p => p?.Id ?? 0)],
            [.. encounter.Portals.Select(p => p?.Locked ?? false)],
            [.. encounter.Collectors]);
        instance.ContentState[StateKey] = JsonSerializer.Serialize(saved);
    }

    static async Task EnsurePresentedLocked(Player player, InstanceState instance, Encounter encounter)
    {
        if (!encounter.Presented)
        {
            bool created = false;
            try
            {
                for (int i = 0; i < encounter.Stages.Length; i++)
                {
                    if (encounter.Portals[i] is not null) continue;
                    var marker = encounter.Stages[i].Portal;
                    // BossTransformTo2..4Spawner are server_only/no_serialise position markers; use BossSpawner's red_transform.ao visual.
                    encounter.Portals[i] = await CampaignBossHelpers.CreateGate(player, BossSpawner,
                        new(BossSpawner, marker.Model, marker.X, marker.Y, marker.Rotation, marker.Z, marker.Code),
                        startLocked: false, lockedState: 2, unlockedState: 1);
                    if (encounter.Portals[i] is not null) created = true;
                }
                encounter.Presented = true;
                created = true;
            }
            finally
            {
                if (created) Save(instance, encounter);
            }
        }
        foreach (var portal in encounter.Portals)
            if (portal is not null) await CampaignBossHelpers.PresentGateForPlayer(player, portal);
        lock (encounter.HydratedPlayers) encounter.HydratedPlayers.Add(player);
    }

    public static async Task Enter(Player player)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter) return;
        await encounter.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
            await EnsurePresentedLocked(player, instance, encounter);
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    public static Task Leaving(Player player)
    {
        if (player.Instance is not { } instance || !Encounters.TryGetValue(instance, out var encounter))
            return Task.CompletedTask;
        lock (encounter.HydratedPlayers) encounter.HydratedPlayers.Remove(player);
        CampaignBossHelpers.ReleaseGatesForPlayer(player, encounter.Portals.OfType<CampaignBossHelpers.ArenaGate>());
        return Task.CompletedTask;
    }

    static SpawnedMonster? FindMonster(GameArea area, uint id) =>
        id == 0 ? null : area.Monsters.GetValueOrDefault(id) ?? area.DormantMonsters.GetValueOrDefault(id);

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter
            || encounter.Complete || player.PlayerLife == 0 || !encounter.Gate.Wait(0)) return;
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current()) return;
            bool hydrated;
            lock (encounter.HydratedPlayers) hydrated = encounter.HydratedPlayers.Contains(player);
            if (!encounter.Presented || !hydrated)
            {
                await EnsurePresentedLocked(player, instance, encounter);
                if (!Current()) return;
            }
            double now = AreaTime(player);
            var at = player.Walk.Position(now);
            if (encounter.Boss == 0)
            {
                var first = encounter.Stages[0].Portal;
                if (Dist(at, (first.X, first.Y)) <= 35) await SpawnForm(player, instance, encounter, 0, Current);
                return;
            }

            var body = encounter.Body ?? FindMonster(area, encounter.Boss);
            encounter.Body = body;
            if (body is { Dead: false, Life: > 0 }) return;
            int next = encounter.Index + 1;
            if (next == encounter.Stages.Length)
            {
                await CampaignBossHelpers.RetireMonsters(player, encounter.Collectors);
                encounter.Collectors.Clear();
                encounter.Complete = true;
                Save(instance, encounter);
                return;
            }

            if (encounter.Travelling == 0)
            {
                var variety = body?.Variety ?? Monsters.Find(Avatar + (encounter.Index + 1));
                if (variety is not { Supported: true }) return;
                byte level = body?.Level ?? (byte)Math.Clamp(MapLevel(player), 1, 100);
                var from = body is not null ? body.Walk.Position(now)
                    : (encounter.Stages[encounter.Index].Portal.X, encounter.Stages[encounter.Index].Portal.Y);
                uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, from.X, from.Y,
                    log: false, ownedCurrent: Current, scripted: true, nonBlocking: true, ownedMaximumLife: 1,
                    owned: (_, monster) =>
                    {
                        monster.DamageImmune = true;
                        monster.NoRewards = true;
                        encounter.Traveller = monster;
                    });
                if (id == 0) return;
                encounter.Travelling = id;
                Save(instance, encounter);
                await CampaignBossHelpers.RetireMonsters(player, [encounter.Boss]);
                return;
            }

            var traveller = encounter.Traveller ?? FindMonster(area, encounter.Travelling);
            if (traveller is null || traveller.Dead || traveller.Life == 0)
            {
                if (await SpawnForm(player, instance, encounter, next, Current))
                {
                    encounter.Travelling = 0;
                    encounter.Traveller = null;
                    Save(instance, encounter);
                }
                return;
            }
            encounter.Traveller = traveller;
            var portal = encounter.Stages[next].Portal;
            var position = traveller.Walk.Position(now);
            if (Dist(position, (portal.X, portal.Y)) <= 9)
            {
                if (await SpawnForm(player, instance, encounter, next, Current))
                {
                    uint previous = encounter.Travelling;
                    encounter.Travelling = 0;
                    encounter.Traveller = null;
                    Save(instance, encounter);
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

    static async Task<bool> SpawnForm(Player player, InstanceState instance, Encounter encounter, int phase, Func<bool> current)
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
        Save(instance, encounter);
        if (encounter.Portals[phase] is { } marker)
        {
            await CampaignBossHelpers.SetGateLocked(player, marker, true);
            Save(instance, encounter);
        }
        for (int i = 0; i < stage.Packs.Length && current(); i++)
        {
            var at = stage.Packs[i];
            if (Monsters.Find(Collector + ((phase * 2 + i) % 8 + 1)) is not { Supported: true } collector) continue;
            uint add = await SpawnMonster(player, collector, level, MonsterRarity.Normal, at.X, at.Y,
                log: false, ownedCurrent: current, owned: (_, monster) => { monster.Aggro = true; monster.NoRewards = true; });
            if (add != 0) encounter.Collectors.Add(add);
        }
        Save(instance, encounter);
        return true;
    }

    static int MapLevel(Player player) => MapRunOf(player) is { Area.Level: > 0 } run
        ? run.Area.Level : ServerLevels.PlayedLevel(Area, player.Seed);
}
