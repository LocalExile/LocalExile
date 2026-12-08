using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class CortexEncounter
{
    internal const string Area = "Synthesis_MapBoss";
    internal const int Venarius = 7603;
    const string Objects = "Metadata/Monsters/LeagueSynthesis/BossArenaObjects/";
    const string PortalModel = "Metadata/Effects/Microtransactions/Town_Portals/Fire_Ice/fire/FirePortalMap.ao";
    static readonly Store<InstanceState, Encounter> Encounters = new();

    internal sealed record Stage(int[] Rows, PlacedTileObject[] Points, ushort Intro, ushort Defeat);
    internal sealed record Arena(AreaPopulation.RoomPoint Narrator, PlacedTileObject Device, Stage[] Stages);
    sealed class Encounter(Arena arena)
    {
        public readonly Arena Arena = arena;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly List<SpawnedMonster> Enemies = [];
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
        public SpawnedMonster? Narrator;
        public uint NarratorId;
        public int Phase;
        public double Next;
        public bool StageAnnounced;
        public bool Complete;
    }

    internal static Arena? Plan(ServerLevels.Level? level)
    {
        if (level is null) return null;
        var (bosses, _) = AreaPopulation.LayoutRoomPoints(level.Records);
        var narrator = bosses.FirstOrDefault(p => p.Name == "mapboss"
            && p.Room?.Contains("/finalboss/", StringComparison.OrdinalIgnoreCase) == true);
        PlacedTileObject? Find(string name) => level.RoomObjects.FirstOrDefault(p =>
            p.Type.Equals(Objects + name, StringComparison.OrdinalIgnoreCase));
        var portals = level.RoomObjects.Where(p => p.Type.Equals(Objects + "MapDeviceSpawnerController",
            StringComparison.OrdinalIgnoreCase)).DistinctBy(p => (p.X, p.Y)).ToArray();
        if (narrator is null || Find("MapDevice") is not { } device || portals.Length != 4
            || Find("SpawnerGolem") is not { } golem1 || Find("SpawnerHumanoid") is not { } humanoid1
            || Find("SpawnerGolem2") is not { } golem2 || Find("SpawnerHumanoid2") is not { } humanoid2)
            return null;

        return new(narrator, device, [
            new([7576], [golem1], 4562, 4563),
            new([7598], [humanoid1], 4564, 4565),
            new([7554, 7556, 7560, 7563], portals, 4566, 0),
            new([7578], [golem2], 4567, 4568),
            new([7600], [humanoid2], 4569, 4570),
        ]);
    }

    internal static Arena? NormalPlan(Player player, ServerLevels.Level? level) =>
        MapModsOf(player)?.Get(Stat.MapUberMapAdditionalSynthesisBoss) > 0 ? null : Plan(level);

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || !player.Connection.PlayerSent || player.PlayerLife == 0) return;
        if (!Encounters.TryGetValue(instance, out var encounter))
        {
            if (NormalPlan(player, player.Layout.Level) is not { } plan) return;
            encounter = Encounters.GetValue(instance, _ => new(plan));
        }
        if (encounter.Complete || !encounter.Gate.Wait(0)) return;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            if (!Current()) return;
            double now = AreaTime(player);
            if (now < encounter.Next) return;
            var arena = encounter.Arena;
            if (encounter.NarratorId == 0)
            {
                if (Dist(player.Walk.Position(now), (arena.Device.X, arena.Device.Y)) > 42
                    || Monsters.Find(Venarius.ToString()) is not { Supported: true } narrator) return;
                encounter.NarratorId = await SpawnMonster(player, narrator, Level(player), MonsterRarity.Unique,
                    arena.Narrator.X, arena.Narrator.Y, log: false, rotation: arena.Narrator.Angle, scripted: true,
                    nonBlocking: true, ownedCurrent: Current, owned: (_, body) =>
                    {
                        body.DamageImmune = true;
                        body.DamageImmune = true;
                        encounter.Narrator = body;
                    });
                if (encounter.NarratorId == 0) return;
                encounter.Next = now + 2;
                if (Current()) await Voice(player, instance, 4560);
                return;
            }

            if (encounter.Phase == arena.Stages.Length)
            {
                await Depart(player, instance, encounter);
                return;
            }

            var stage = arena.Stages[encounter.Phase];
            if (!encounter.StageAnnounced)
            {
                if (encounter.Phase == 0) await Voice(player, instance, 4561);
                if (!Current()) return;
                await Voice(player, instance, stage.Intro);
                if (!Current()) return;
                encounter.StageAnnounced = true;
                if (stage.Points.Length > 1)
                    await CampaignBossHelpers.SpawnTimedEffect(player, encounter.Effects, (arena.Device.X, arena.Device.Y),
                        arena.Device.Model, double.PositiveInfinity);
            }

            for (int i = encounter.Enemies.Count; i < stage.Rows.Length && Current(); i++)
            {
                if (Monsters.Find(stage.Rows[i].ToString()) is not { Supported: true } variety) return;
                var point = stage.Points[i];
                uint id = await SpawnMonster(player, variety, Level(player),
                    stage.Points.Length == 1 ? MonsterRarity.Unique : MonsterRarity.Normal, point.X, point.Y,
                    log: false, rotation: point.Rotation, ownedCurrent: Current, owned: (_, body) =>
                    {
                        body.Aggro = true;
                        body.NoRewards = stage.Points.Length == 1;
                        encounter.Enemies.Add(body);
                    });
                if (id == 0) return;
                if (stage.Points.Length > 1 && Current())
                    await CampaignBossHelpers.SpawnTimedEffect(player, encounter.Effects, (point.X, point.Y),
                        PortalModel, double.PositiveInfinity);
            }

            if (encounter.Enemies.Count != stage.Rows.Length || encounter.Enemies.Any(body => !body.Dead)) return;
            encounter.Enemies.Clear();
            encounter.StageAnnounced = false;
            encounter.Phase++;
            encounter.Next = AreaTime(player) + 1.2;
            if (Current() && encounter.Effects.Count != 0)
                await CampaignBossHelpers.ClearAllEffects(player, encounter.Effects);
            if (Current() && stage.Defeat != 0) await Voice(player, instance, stage.Defeat);
        }
        finally
        {
            encounter.Gate.Release();
        }
    }

    // The narrator departs once the last combat phase dies. Keep the native Venarius row for the map
    // completion, Atlas notification and loot, and use the non-player kill path for the departure.
    static async Task Depart(Player player, InstanceState instance, Encounter encounter)
    {
        if (encounter.Narrator is not { } narrator) return;
        uint id = encounter.NarratorId;
        using (ProjectileMutation(player, advance: false))
        {
            if (!ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
            encounter.Complete = true;
            narrator.Dead = true;
            narrator.Life = 0;
            narrator.ActionGeneration++;
        }
        await MonsterKilled(player, id, narrator, byMinion: true, byHit: false);
        await TickMapRunBoss(player, force: true);
        await Voice(player, instance, 4571);
        await CampaignBossHelpers.RetireMonsters(player, [id]);
    }

    static async Task Voice(Player player, InstanceState instance, ushort line)
    {
        foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player))
            if (ReferenceEquals(peer.Instance, instance) && peer.Connection.PlayerSent && !peer.Closed && !peer.LeavingArea)
                await Send(peer, InstanceNpcs.TextAudio(0, 380, line), $"Cortex NPCTextAudio {line}");
    }

    static byte Level(Player player) => (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run
        ? run.Area.Level : ServerLevels.PlayedLevel(Area, player.Seed), 1, 100);
}
