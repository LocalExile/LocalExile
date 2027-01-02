using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Ancient Sculptor (Bazaar map boss): its skills TriggerSpawnersMapMaleStatue [6024] and
/// TriggerSpawnersMapFemaleStatue [6025] wake one large statue each. Their trigger_spawners_override_row
/// (12 and 13) is the client's TriggerSpawners row, one based: rows 11 and 12 of
/// data/triggerspawners.datc64 name the two spawner objects the arena's tiles place (client.db keeps
/// only the string offsets of that column). Each spawner draws the .ao of the MapBoss statue variety
/// beside it below. The spawners are server objects (StatueSpawner.ot), so they are sent here as the
/// Labyrinth's are, transitioned once the monster stands and then removed from every client so the
/// pedestal's statue is gone: the instance keeps the opened entry so Place does not recreate it, and a
/// later joiner is sent no spawner, since the shared removal takes its create out of the area's replay
/// (no stone). Unlike the Labyrinth's they stand whole until then, and are sent unblocked: the server
/// keeps no walk block for them.
/// Half life is poewiki's "about 50%"; the statues are normal monsters without rewards, outside the
/// remaining count (ours).
/// </summary>
public static class AncientSculptorStatues
{
    public static readonly string[] Areas = ["MapWorldsBazaar", "MapAtlasBazaar", "MapTier10_3", "Map2Tier10_3"];
    public const string Sculptor = "Metadata/Monsters/Undying/CityStalkerMaleMapBossBazaar";

    // ContentState: set by the tick that sees a Sculptor at half life, to its level. The statues then
    // come even if it dies.
    const string Woken = "AncientSculptor.Woken";

    // StatueSpawner.ot's components (LabyrinthTrials.Blob).
    static readonly string[] Components = ["Positioned", "BaseEvents", "Animated", "Transitionable",
        "TriggerableBlockage"];

    static readonly (int Effect, int Row, string Spawning, string Spawner, string Statue)[] Statues =
    [
        (6024, 12, "ancient-sculptor-statue-6024",
            "Metadata/Monsters/Statue/MaleLarge/Spawner_StoneStatueLargeMaleMapBoss",
            "Metadata/Monsters/Statue/StoneStatueLargeBossMaleMapBoss"),
        (6025, 13, "ancient-sculptor-statue-6025",
            "Metadata/Monsters/Statue/FemaleLarge/Spawner_GoldStatueLargeFemaleMapBoss",
            "Metadata/Monsters/Statue/GoldStatueLargeBossFemaleMapBoss"),
    ];

    // The area's Sculptors, noted as they are admitted, so that no tick searches the monsters for them.
    sealed class Watch
    {
        public uint[] Bosses = [];
        public bool Searched;
        public readonly HashSet<string> Reported = [];
        // Spawner types the layout does not place, or whose statue cannot be created.
        public readonly HashSet<string> Missing = [];
    }

    // Weakly keyed by the area: nothing to remove when it ends.
    static readonly RuleTable<GameArea, Watch> Watches = new();

    /// <summary>GameHooks.MonsterSpawned.</summary>
    public static void Spawned(Player player, uint id, SpawnedMonster monster)
    {
        if (monster.Variety?.Id != Sculptor) return;
        var watch = Watches.GetOrCreateValue(player.Area);
        if (Array.IndexOf(watch.Bosses, id) < 0) watch.Bosses = [.. watch.Bosses, id];
    }

    public static async Task Tick(Player player)
    {
        var watch = Watches.GetOrCreateValue(player.Area);
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused
            || !IsMonsterRunner(player) || player.Layout.Level is not { } level || Settled(player, watch))
            return;
        var instance = player.Instance;
        foreach (var statue in Statues)
        {
            if (!StillRuns(player, instance)) return;
            if (!instance.World.SceneObjects.ContainsKey(statue.Spawner))
                await Place(player, instance, level, watch, statue.Spawner);
        }
        if (!StillRuns(player, instance)) return;
        if (!instance.ContentState.TryGetValue(Woken, out var woken) && (woken = Wake(player, watch)) is null) return;
        foreach (var statue in Statues)
        {
            // The runner may leave while the spawners or the statue before are being sent.
            if (!StillRuns(player, instance)) return;
            await Step(player, watch, statue, woken);
        }
    }

    static bool StillRuns(Player player, InstanceState instance) => CurrentGameWork && !player.Closed
        && !player.LeavingArea && ReferenceEquals(player.Instance, instance) && IsMonsterRunner(player);

    // Done when each spawner is Open, or Missing: layout does not place it or its statue cannot be created.
    static bool Settled(Player player, Watch watch)
    {
        foreach (var statue in Statues)
        {
            if (watch.Missing.Contains(statue.Spawner)) continue;
            if (!player.Instance.World.SceneObjects.TryGetValue(statue.Spawner, out var entry)
                || entry.Object.TransitionState != LabyrinthTrials.Open)
                return false;
        }
        return true;
    }

    static async Task Place(Player player, InstanceState instance, ServerLevels.Level level,
        Watch watch, string spawner)
    {
        // One Place per spawner at a time, as Step brackets the statue create: the send writes
        // SceneObjects only after it returns, so a runner that changes mid-send must not create
        // a second spawner. Cleared in finally, so a refused or thrown send leaves the next
        // tick free to try again.
        var placing = $"AncientSculptor.Placing.{spawner}";
        if (!instance.SetState(placing)) return;
        try
        {
            if (watch.Missing.Contains(spawner))
                return;
            if (level.TileMonsterObjects.FirstOrDefault(o => o.Type == spawner) is not { } at)
            {
                watch.Missing.Add(spawner);
                if (watch.Reported.Add(spawner))
                    Console.WriteLine($"[gateway] Ancient Sculptor: no {spawner} in {player.Layout.Id}");
                return;
            }
            uint id = player.TakeObjectId();
            float scale = at.Scale > 0 && float.IsFinite(at.Scale) ? at.Scale : 1f;
            float? height = float.IsFinite(at.Z) && at.Z != 0 ? at.Z : null;
            byte[] blob = LabyrinthTrials.Blob(Components, at.Model, at.X, at.Y, at.Rotation, scale,
                LabyrinthTrials.Closed, height, blockage: true, blocked: false);
            if (await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(spawner), blob),
                    $"0x02bb statue spawner 0x{id:x} at ({at.X}, {at.Y})",
                    still: () => StillRuns(player, instance), wake: true, awaitBirth: false))
                instance.World.SceneObjects[spawner] = (id, spawner,
                    new(at.X, at.Y, [], at.Rotation, height, TransitionState: LabyrinthTrials.Closed));
        }
        finally
        {
            instance.ClearState(placing);
        }
    }

    // With two map bosses, either one at half life wakes them.
    static string? Wake(Player player, Watch watch)
    {
        // Once per area: the ones admitted before this module was loaded.
        if (!watch.Searched)
        {
            watch.Searched = true;
            foreach (var (id, monster) in player.Area.Monsters) Spawned(player, id, monster);
        }
        foreach (var bossId in watch.Bosses)
            if (player.Area.Monsters.TryGetValue(bossId, out var boss) && boss.Hostile && !boss.Dead && boss.Life > 0
                && (ulong)boss.Life * 2 <= boss.MaxLife)
                return player.Instance.ContentState.GetOrAdd(Woken, boss.Level.ToString(CultureInfo.InvariantCulture));
        return null;
    }

    static async Task Step(Player player, Watch watch,
        (int Effect, int Row, string Spawning, string Spawner, string Statue) statue, string level)
    {
        var instance = player.Instance;
        if (watch.Missing.Contains(statue.Spawner)) return;
        var scenes = instance.World.SceneObjects;
        if (!scenes.TryGetValue(statue.Spawner, out var pedestal)) return;
        var at = pedestal.Object;
        if (!instance.Transitioned(statue.Spawner, at.GridX, at.GridY))
        {
            if (NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), statue.Effect, 1),
                Stat.TriggerSpawnersOverrideRow) != statue.Row
                || Monsters.Find(statue.Statue) is not { Supported: true } variety)
            {
                if (watch.Reported.Add(statue.Statue))
                    Console.WriteLine($"[gateway] Ancient Sculptor: {statue.Statue} cannot be created");
                watch.Missing.Add(statue.Spawner);
                return;
            }
            // Two states: being created (here, one runner at a time) and standing (the spawner's
            // Transition, at admission).
            if (!instance.SetState(statue.Spawning)) return;
            var spot = WalkableNear(player, (at.GridX, at.GridY));
            uint id = 0;
            try
            {
                id = await SpawnMonster(player, variety, byte.Parse(level, CultureInfo.InvariantCulture),
                    MonsterRarity.Normal, spot.X, spot.Y, unrisen: false, rotation: at.Rotation,
                    ownedCurrent: () => ReferenceEquals(player.Instance, instance),
                    owned: (_, monster) =>
                    {
                        instance.Transition(statue.Spawner, at.GridX, at.GridY);
                        monster.NoRewards = monster.ExcludedFromRemaining = monster.Aggro = true;
                        monster.BusyUntil = AreaTime(player) + Emerges.Seconds(variety) + 0.3;
                        spot = monster.Walk.Position(AreaTime(player));
                    });
            }
            finally
            {
                instance.ClearState(statue.Spawning);
            }
            if (id == 0 || !StillRuns(player, instance)) return;
            bool Still() => StillRuns(player, instance);
            // It steps down from the pedestal (the Labyrinth statues' wake).
            if (Emerges.ClipIndex(variety) is uint clip)
                await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, clip, 0), null, Still);
            if (!StillRuns(player, instance)) return;
            if (Emerges.SkillId is ushort emerge)
            {
                await SendWorldRecord(player, id,
                    InstanceProtocol.ActionStarted(id, spot.X, spot.Y, spot.X, spot.Y, emerge,
                        0xffff, player.MonsterOrderFlags), null, Still);
                if (!Still()) return;
                await SendWorldRecord(player, id, InstanceProtocol.ActionEnded(id), null, Still);
            }
        }
        // The stone goes once its monster stands: open the spawner's transition, then remove the object
        // itself so the pedestal's statue is gone for every player who has it. A runner that left in
        // between leaves this to the next one. The SceneObjects entry stays Open so Place does not
        // recreate it, and a later joiner is sent no spawner: the shared removal takes its create out of the
        // area's replay (no stone).
        if (at.TransitionState == LabyrinthTrials.Open || !StillRuns(player, instance)) return;
        var area = player.Area;
        if (await SendWorldRecord(player, pedestal.Id, () => InstanceEntities.TransitionableUpdate(pedestal.Id,
                LabyrinthTrials.TransitionableIndex(statue.Spawner), LabyrinthTrials.Open),
            $"0x02bc statue spawner 0x{pedestal.Id:x} opens", still: () => StillRuns(player, instance)))
        {
            scenes[statue.Spawner] = (pedestal.Id, statue.Spawner, at with { TransitionState = LabyrinthTrials.Open });
            await RemoveThroughPlayersHere(player, area, instance, pedestal.Id,
                $"0x02bd statue spawner 0x{pedestal.Id:x} removed once its monster stands");
        }
    }
}
