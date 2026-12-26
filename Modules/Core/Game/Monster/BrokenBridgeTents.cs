using System.Text.Json;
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

    const double ExitPause = 1.5;
    const double FirstRetry = .5;
    const double MaxRetry = 8;

    sealed record SavedAmbush(string TentKey, int Remaining, double NextExit, double RetryDelay = 0);

    sealed record Ambush((int X, int Y) At, int Range, string Key, List<ArenaMarker> Tents)
    {
        public ArenaMarker? Tent;
        public int Remaining;
        public double NextExit;
        public double RetryDelay;

        // The trigger stays consumed. Only unfinished rolls survive a Game module reload.
        public bool Restore(InstanceState instance)
        {
            if (!instance.HasState(Key)) return true;
            if (!instance.ContentState.TryGetValue(Key, out var json)) return false;
            try
            {
                if (JsonSerializer.Deserialize<SavedAmbush>(json) is not { Remaining: >= 1 and <= 3 } saved)
                    return false;
                Tent = Tents.Find(t => t.Key == saved.TentKey);
                Remaining = saved.Remaining;
                NextExit = saved.NextExit;
                RetryDelay = saved.RetryDelay;
                return Tent is not null;
            }
            catch (JsonException) { return false; }
        }

        public void Save(InstanceState instance)
        {
            if (Remaining == 0) instance.ContentState.TryRemove(Key, out _);
            else instance.ContentState[Key] = JsonSerializer.Serialize(
                new SavedAmbush(Tent!.Key, Remaining, NextExit, RetryDelay));
        }
    }

    readonly InstanceState instance;
    readonly List<ArenaMarker> markers = [];
    readonly List<ArenaMarker> camp = [];
    readonly List<Ambush> pending = [];
    bool bound;

    public BrokenBridgeTents(Player runner)
    {
        instance = runner.Instance;
        if (runner.Layout.Level is not { } level) return;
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
                    if (QuestObjectTypes.Find(o.Type) is not { } info || !QuestObject.CanSerialize(info.Components))
                        continue;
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
            var ambush = new Ambush((point.X, point.Y), range, state, roadside);
            if (ambush.Restore(instance)) pending.Add(ambush);
        }
    }

    bool CanRun(Player runner) => CurrentGameWork && !runner.Closed && !runner.LeavingArea
        && ReferenceEquals(runner.Instance, instance) && runner.Connection.PlayerSent
        && runner.Area.Owned && runner.Connection.WorldOutput is { Started: true, Closed: false };

    public async Task Step(Player runner, double now)
    {
        if (!CanRun(runner)) return;
        if (!bound)
        {
            bound = await BindSceneMarkers(runner, markers, "Broken Bridge bandit tent");
            if (!bound || !CanRun(runner)) return;
        }
        if (pending.Count == 0) return;
        var players = runner.Frames.Players();
        for (int i = pending.Count - 1; i >= 0; --i)
        {
            var ambush = pending[i];
            if (ambush.Tent is null)
            {
                if (MonsterPerception.NearestLiving(runner, players, ambush.At, now, ambush.Range) is null) continue;
                if (!instance.SetState(ambush.Key))
                {
                    pending.RemoveAt(i);
                    continue;
                }
                var rng = AreaRng(runner);
                ambush.Tent = ambush.Tents[rng.Next(ambush.Tents.Count)];
                ambush.Remaining = rng.Next(1, 4);
            }
            else if (now < ambush.NextExit) continue;

            // The party shares one roll. A delayed tick releases just one bandit, even if the
            // player who started the ambush has moved on or a different player runs the area.
            if (ambush.Remaining > 0) await Release(runner, ambush, now);
            if (ambush.Remaining == 0) pending.RemoveAt(i);
            if (!CanRun(runner)) return;
        }
    }

    async Task Release(Player runner, Ambush ambush, double now)
    {
        byte level = (byte)Math.Clamp(ServerLevels.AreaLevel(runner.Layout.Id), 1, 100);
        // Keep the roll on rejected admission. Advance it with the actual spawn, before any
        // presentation awaits, even if the actor dies or the runner leaves immediately afterwards.
        // Back off repeated placement searches while the entrance is blocked, without losing the ambush.
        ambush.RetryDelay = Math.Clamp(ambush.RetryDelay * 2, FirstRetry, MaxRetry);
        ambush.NextExit = now + ambush.RetryDelay;
        ambush.Save(instance);
        void Admitted(double flapEnd)
        {
            --ambush.Remaining;
            ambush.RetryDelay = 0;
            ambush.NextExit = flapEnd + ExitPause;
            ambush.Save(instance);
        }
        if (!await EmergeFromTent(runner, ambush.Tent!, Thrall, level, null, null, () => CanRun(runner), Admitted))
        {
            ambush.Remaining = 0;
            ambush.Save(instance);
        }
    }

    public bool HasCamp => bound && camp.Count != 0;

    public async Task Reinforce(Player runner, uint bossId, byte level, int count, HashSet<uint> adds,
        Func<bool> current)
    {
        bool Current() => CanRun(runner) && current();
        if (!Current()) return;
        int start = AreaRng(runner).Next(camp.Count);
        for (int i = 0; i < Math.Min(count, camp.Count) && Current(); ++i)
            await EmergeFromTent(runner, camp[(start + i) % camp.Count], i % 2 == 0 ? Stalwart : Archer,
                level, bossId, adds, Current);
    }

    // False only for permanently unusable tents. A busy entrance or rejected create can be retried.
    static async Task<bool> EmergeFromTent(Player runner, ArenaMarker tent, string type, byte level,
        uint? bossId, HashSet<uint>? adds, Func<bool> current, Action<double>? admitted = null)
    {
        // The bandit can fight after its own exit. The opening stays occupied until the longer
        // forest_unique_tent flap clip finishes. Model 2 uses a 24 fps track.
        var (action, seconds, flapSeconds) = tent.Type[^1] switch
        {
            '1' => ("Emerge", 28 / 30d, 80 / 30d),
            '2' => ("Emerge2", 34 / 30d, 60 / 24d),
            _ => ("Emerge3", 67 / 30d, 100 / 30d)
        };
        if (Monsters.Find(type) is not { Supported: true } variety || variety.Id != type
            || SkillsFor(runner).ActionSkillId(action) is not ushort skill) return false;
        // A clipped room may put a tent over void. Consume that trigger without relocating a
        // bandit to an unrelated stretch of road. Allow small corrections for blocked entrances.
        const int radius = 12;
        int size = Math.Clamp(variety.ObjectSize - 1, 0, 127);
        var layout = runner.Layout;
        var blockers = runner.MonsterPlacementBlockers(0);
        var origin = (tent.X, tent.Y);
        bool hasFloor = false;
        bool Floor(int x, int y)
        {
            if (Dist(origin, (x, y)) > radius || !layout.WalkableFor(x, y, size)) return false;
            hasFloor = true;
            return !runner.Barrier.Contains((x, y));
        }
        var exit = CollisionEscape.Clear(origin, layout.GridW, layout.GridH, Floor, blockers, size)
            ? origin : CollisionEscape.Find(origin, layout.GridW, layout.GridH, Floor, blockers, radius, size);
        if (exit is not { } spawn) return hasFloor;

        uint id = await SpawnPackMonster(0, runner, variety, level, MonsterRarity.Normal, spawn.X, spawn.Y,
            unrisen: false, rotation: tent.Rotation, placement: MonsterPlacement.Established,
            instanceOwned: true, ownedCurrent: current,
            onAdmission: (_, _) => admitted?.Invoke(AreaTime(runner) + flapSeconds),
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
        if (id == 0 || !current() || !runner.Area.Monsters.TryGetValue(id, out var actor) || !Alive(actor))
            return true;

        // Flap movement is transient. Joining players should only replay the tent's create.
        foreach (var viewer in ActivePlayers(runner))
            if (viewer.Connection.WorldOutput is { Started: true, Closed: false })
                runner.Area.Delta.Add(tent.Id, InstanceProtocol.AnimationUpdate(tent.Id, 0, 0, 1), only: viewer);
        var at = actor.SpawnAnchor;
        ushort seq = actor.NextSequence();
        // The client creates actors in the last phase. A first-phase action for a new actor
        // waits until the next frame, showing the idle bandit outside the tent for one tick.
        uint order = runner.Area.Delta.HasCreateFor(id, runner) ? WorldOrder.Last.Key : WorldOrder.First.Key;
        await SendWorldRecords(runner, id, () =>
            [InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, skill, seq, 0x0800, id,
                header: 0, orderKey: order),
                InstanceProtocol.ActionEnded(id, order, 0)],
            $"Broken Bridge {action} from tent {tent.X},{tent.Y}", still: () => current() && Alive(actor));
        return true;
    }
}
