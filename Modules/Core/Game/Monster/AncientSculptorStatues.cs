using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Ancient Sculptor (Bazaar map boss): its skills TriggerSpawnersMapMaleStatue [6024] and TriggerSpawnersMapFemaleStatue
/// [6025] wake one large statue each. Their trigger_spawners_override_row (12 and 13) is the client's TriggerSpawners row,
/// one based: rows 11 and 12 of data/triggerspawners.datc64 name the two spawner objects the arena's tiles place (client.db
/// keeps only the string offsets of that column). Each spawner draws the .ao of the MapBoss statue variety beside it below.
/// The spawners are server objects (StatueSpawner.ot), so they are sent here as the Labyrinth's are: standing from the
/// start, then transitioned and unblocked once the monster steps down (WakeStatues).
/// Half life is poewiki's "about 50%"; the statues are normal monsters without rewards, outside the remaining count (ours).
/// </summary>
public static class AncientSculptorStatues
{
    public static readonly string[] Areas = ["MapWorldsBazaar", "MapAtlasBazaar", "MapTier10_3", "Map2Tier10_3"];
    public const string Sculptor = "Metadata/Monsters/Undying/CityStalkerMaleMapBossBazaar";

    // ContentState: set by the tick that sees a Sculptor at half life, to its level. The statues then come even if it dies.
    const string Woken = "AncientSculptor.Woken";

    static readonly (int Effect, int Row, string State, string Spawner, string Statue)[] Statues =
    [
        (6024, 12, "ancient-sculptor-statue-6024", "Metadata/Monsters/Statue/MaleLarge/Spawner_StoneStatueLargeMaleMapBoss",
            "Metadata/Monsters/Statue/StoneStatueLargeBossMaleMapBoss"),
        (6025, 13, "ancient-sculptor-statue-6025", "Metadata/Monsters/Statue/FemaleLarge/Spawner_GoldStatueLargeFemaleMapBoss",
            "Metadata/Monsters/Statue/GoldStatueLargeBossFemaleMapBoss"),
    ];

    sealed class Watch
    {
        public List<uint> Bosses = [];
        public int Counted = -1;
        public readonly HashSet<string> Reported = [];
    }

    static readonly ConditionalWeakTable<GameArea, Watch> Watches = new();

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused
            || !IsMonsterRunner(player) || player.Layout.Level is not { } level)
            return;
        var instance = player.Instance;
        var scenes = instance.World.SceneObjects;
        if (Statues.All(s => instance.HasState(s.State) && scenes.TryGetValue(s.Spawner, out var done)
                && done.Object.TransitionState == LabyrinthTrials.Open))
            return;
        var watch = Watches.GetOrCreateValue(player.Area);
        foreach (var (_, _, _, spawner, _) in Statues)
        {
            if (scenes.ContainsKey(spawner)) continue;
            if (level.TileMonsterObjects.FirstOrDefault(o => o.Type == spawner) is not { } at)
            {
                if (watch.Reported.Add(spawner)) Console.WriteLine($"[gateway] Ancient Sculptor: no {spawner} in {player.Layout.Id}");
                continue;
            }
            uint id = player.TakeObjectId();
            byte[] blob = LabyrinthTrials.Blob(spawner, at.Model, at.X, at.Y, at.Rotation, at.Scale, LabyrinthTrials.Closed, at.Z);
            if (await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(spawner), blob),
                    $"0x02bb statue spawner 0x{id:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
                scenes[spawner] = (id, spawner, new(at.X, at.Y, [], at.Rotation, at.Z, TransitionState: LabyrinthTrials.Closed));
        }

        if (!instance.ContentState.TryGetValue(Woken, out var woken))
        {
            // The bosses' ids are found by a scan, then looked up directly. Two map bosses may not be admitted together.
            if (watch.Bosses.Count < 2 && watch.Counted != player.Area.Monsters.Count)
            {
                watch.Counted = player.Area.Monsters.Count;
                watch.Bosses = [.. player.Area.Monsters.Where(p => p.Value.Variety?.Id == Sculptor).Select(p => p.Key)];
            }
            // With two map bosses, either one at half life wakes them.
            foreach (uint bossId in watch.Bosses)
                if (player.Area.Monsters.TryGetValue(bossId, out var boss) && boss.Variety?.Id == Sculptor && boss.Hostile
                    && !boss.Dead && boss.Life > 0 && (ulong)boss.Life * 2 <= boss.MaxLife)
                    woken = instance.ContentState.GetOrAdd(Woken, boss.Level.ToString(CultureInfo.InvariantCulture));
            if (woken is null) return;
        }
        byte monsterLevel = byte.Parse(woken, CultureInfo.InvariantCulture);

        foreach (var (effect, row, done, spawner, statue) in Statues)
        {
            // The runner may leave while the statue before is being spawned.
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return;
            if (!scenes.TryGetValue(spawner, out var pedestal)) continue;
            if (!instance.HasState(done))
            {
                var stats = NativeMonsterSkillStats(SkillsFor(player), effect, 1);
                if (NativeMonsterStat(stats, Stat.TriggerSpawnersOverrideRow) != row
                    || Monsters.Find(statue) is not { Supported: true } variety)
                {
                    if (watch.Reported.Add(statue)) Console.WriteLine($"[gateway] Ancient Sculptor: {statue} cannot be created");
                    continue;
                }
                var spot = WalkableNear(player, (pedestal.Object.GridX, pedestal.Object.GridY));
                uint id = 0;
                // Claimed across the await; given back when nothing was created, and the next tick tries again.
                instance.SetState(done);
                try
                {
                    id = await SpawnMonster(player, variety, monsterLevel, MonsterRarity.Normal, spot.X, spot.Y,
                        unrisen: false, rotation: pedestal.Object.Rotation, owned: (_, m) =>
                        {
                            m.NoRewards = m.ExcludedFromRemaining = m.Aggro = true;
                            m.BusyUntil = AreaTime(player) + Emerges.Seconds(variety) + 0.3;
                        });
                }
                finally
                {
                    if (id == 0) instance.ClearState(done);
                }
                if (id == 0) continue;
                // It steps down from the pedestal (the Labyrinth statues' wake).
                if (Emerges.ClipIndex(variety) is uint clip)
                    await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, clip, 0), null);
                if (Emerges.SkillId is ushort emerge)
                {
                    await SendWorldRecord(player, id, InstanceProtocol.ActionStarted(id, spot.X, spot.Y, spot.X, spot.Y, emerge,
                        0xffff, player.MonsterOrderFlags), null);
                    await SendWorldRecord(player, id, InstanceProtocol.ActionEnded(id), null);
                }
            }
            // The stone goes once its monster stands. A runner that left in between leaves this to the next one.
            if (pedestal.Object.TransitionState == LabyrinthTrials.Open || player.Closed || player.LeavingArea) continue;
            await SendWorldRecord(player, pedestal.Id, InstanceEntities.TransitionableUpdate(pedestal.Id,
                LabyrinthTrials.TransitionableIndex(spawner), LabyrinthTrials.Open), $"0x02bc statue spawner 0x{pedestal.Id:x} opens");
            await SendWorldRecord(player, pedestal.Id, InstanceEntities.BlockageUpdate(pedestal.Id, false), null);
            scenes[spawner] = (pedestal.Id, spawner, pedestal.Object with { TransitionState = LabyrinthTrials.Open });
        }
    }
}
