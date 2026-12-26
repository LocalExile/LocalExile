using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

// These .arm lines look like scenery but the client expects a server-created object for each
// TentBanditSpawner. BanditAmbushPoint is a server-only marker shared by the tents in its room.
internal sealed class BrokenBridgeTents
{
    const string Camp = "Metadata/Monsters/BanditLeaderDexInt/TentBanditSpawnerKraityn";
    const string Road = "Metadata/Monsters/Bandits/TentBanditSpawner";
    const string AmbushPoint = "Metadata/Monsters/Bandits/BanditAmbushPoint";
    const string Thrall = "Metadata/Monsters/Bandits/BanditMeleePunctureKraitynSpecific";
    const string Stalwart = "Metadata/Monsters/Bandits/BanditGuardMeleePunctureSpawner";
    const string Archer = "Metadata/Monsters/Bandits/BanditGuardBowBurningArrowSpawner";

    sealed record Ambush((int X, int Y) At, int Range, string Key, List<ArenaMarker> Tents);

    readonly List<ArenaMarker> markers = [];
    readonly List<ArenaMarker> camp = [];
    readonly List<Ambush> pending = [];
    bool bound;

    public BrokenBridgeTents(Player runner)
    {
        if (runner.Layout.Level is not { } level) return;
        var instance = runner.Instance;
        var world = instance.World;
        var ranges = new Random(unchecked((int)runner.Seed));
        var seen = new HashSet<(int, int)>();
        foreach (var room in level.RoomObjects.GroupBy(o => o.SourceRoom))
        {
            if (room.Key is null) continue;
            List<ArenaMarker>? roadside = null;
            foreach (var o in room)
            {
                bool bossTent = o.Type is Camp + "1" or Camp + "2" or Camp + "3";
                if (!bossTent && o.Type is not (Road + "1" or Road + "2" or Road + "3")) continue;
                if (!seen.Add((o.X, o.Y))) continue;
                string key = $"BrokenBridge.Tent:{o.X},{o.Y}";
                if (!world.SceneObjects.TryGetValue(key, out var entry))
                {
                    if (QuestObjectTypes.Find(o.Type) is not { } info || !QuestObject.CanSerialize(info.Components)) continue;
                    var obj = new QuestObject(o.X, o.Y, info.Components, o.Rotation, float.IsNaN(o.Z) ? null : o.Z)
                        { Flipped = o.Mirrored, Scale = o.Scale };
                    world.SceneObjects[key] = entry = (world.TakeObjectId(), o.Type, obj);
                }
                var marker = new ArenaMarker(entry.Id, key, o.Type, o.X, o.Y, o.Rotation, entry.Object.Height);
                markers.Add(marker);
                if (bossTent) camp.Add(marker);
                else (roadside ??= []).Add(marker);
            }
            if (roadside is null || room.FirstOrDefault(o => o.Type == AmbushPoint) is not { } point) continue;
            string state = $"BrokenBridge.Ambush:{point.X},{point.Y}";
            // Vary the approach distance even at single tents. The room supplies the point, not a radius.
            int range = ranges.Next(20, 33);
            if (!instance.HasState(state)) pending.Add(new((point.X, point.Y), range, state, roadside));
        }
    }

    public async Task Step(Player runner, double now)
    {
        if (!bound)
        {
            bound = await BindSceneMarkers(runner, markers, "Broken Bridge bandit tent");
            if (!bound) return;
        }
        if (pending.Count == 0) return;
        var players = runner.Frames.Players();
        for (int i = pending.Count - 1; i >= 0; --i)
        {
            var ambush = pending[i];
            if (MonsterPerception.NearestLiving(runner, players, ambush.At, now, ambush.Range) is null) continue;
            pending.RemoveAt(i);
            await Trigger(runner, ambush);
        }
    }

    async Task Trigger(Player runner, Ambush ambush)
    {
        var instance = runner.Instance;
        if (!instance.SetState(ambush.Key)) return;
        var tent = ambush.Tents[AreaRng(runner).Next(ambush.Tents.Count)];
        byte level = (byte)Math.Clamp(ServerLevels.AreaLevel(runner.Layout.Id), 1, 100);
        if (!await EmergeFromTent(runner, tent, Thrall, level, null, null, () => runner.Instance == instance))
        {
            instance.ClearState(ambush.Key);
            pending.Add(ambush);
        }
    }

    public bool HasCamp => bound && camp.Count != 0;

    public async Task Reinforce(Player runner, uint bossId, byte level, int count, HashSet<uint> adds, Func<bool> current)
    {
        int start = AreaRng(runner).Next(camp.Count);
        for (int i = 0; i < Math.Min(count, camp.Count) && current(); ++i)
            await EmergeFromTent(runner, camp[(start + i) % camp.Count], i % 2 == 0 ? Stalwart : Archer,
                level, bossId, adds, current);
    }

    static async Task<bool> EmergeFromTent(Player runner, ArenaMarker tent, string type, byte level,
        uint? bossId, HashSet<uint>? adds, Func<bool> current)
    {
        // The three tent models have matching basic actions on both the bow and melee bandit rigs.
        // Keep the AI from cancelling the exit before the actor reaches the mouth of the tent.
        var (action, frames) = tent.Type[^1] switch { '1' => ("Emerge", 28), '2' => ("Emerge2", 34), _ => ("Emerge3", 67) };
        if (Monsters.Find(type) is not { Supported: true } variety || variety.Id != type
            || SkillsFor(runner).ActionSkillId(action) is not ushort skill) return false;
        // A clipped room may put a tent over void. Consume that trigger without relocating a
        // bandit to an unrelated stretch of road. Allow small corrections for blocked entrances.
        const int radius = 12;
        int size = Math.Clamp(variety.ObjectSize - 1, 0, 127);
        var layout = runner.Layout;
        var blockers = runner.MonsterPlacementBlockers(0);
        var origin = (tent.X, tent.Y);
        bool Floor(int x, int y) => Dist(origin, (x, y)) <= radius && layout.WalkableFor(x, y, size)
            && !runner.Barrier.Contains((x, y));
        var exit = CollisionEscape.Clear(origin, layout.GridW, layout.GridH, Floor, blockers, size)
            ? origin : CollisionEscape.Find(origin, layout.GridW, layout.GridH, Floor, blockers, radius, size);
        if (exit is not { } spawn) return true;

        double seconds = frames / 30d;
        uint id = await SpawnMonster(runner, variety, level, MonsterRarity.Normal, spawn.X, spawn.Y,
            unrisen: false, rotation: tent.Rotation, placement: MonsterPlacement.Established, instanceOwned: true, ownedCurrent: current,
            owned: (mid, mob) =>
            {
                mob.BusyUntil = AreaTime(runner) + seconds;
                EmergeStartsLocked(runner, mob, seconds);
                MonsterBrains.SetAggro(mob, true);
                if (bossId is null) return;
                mob.SummonerId = bossId;
                mob.NoRewards = true;
                adds!.Add(mid);
            });
        if (id == 0) return false;
        if (!current() || !runner.Area.Monsters.TryGetValue(id, out var actor) || !Alive(actor)) return true;

        // Flap movement is transient. Joining players should only replay the tent's create.
        foreach (var viewer in ActivePlayers(runner))
            runner.Area.Delta.Add(tent.Id, InstanceProtocol.AnimationUpdate(tent.Id, 0, 0, 1), only: viewer);
        var at = actor.SpawnAnchor;
        ushort seq = actor.NextSequence();
        await SendWorldRecords(runner, id, () =>
            [InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, skill, seq, 0x0800, id), InstanceProtocol.ActionEnded(id)],
            $"Broken Bridge {action} from tent {tent.X},{tent.Y}", still: () => current() && Alive(actor));
        return true;
    }
}
