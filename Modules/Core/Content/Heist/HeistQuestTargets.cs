using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const string Prefix = "Metadata/Terrain/Leagues/Heist/Objects/Quest/";
    const string TargetKey = "Heist.quest.target";
    const string Planted = "Heist.quest.planted";
    const string Meeting = "Heist.quest.meeting";
    const string Fiance = "Heist.quest.fiance";

    static void RegisterTargets(string id, HeistMissionController missions)
    {
        GameEvents.ObjectUse.Add(id, (p, use, at) => Interact(p, use.TargetId, at, missions));
        GameEvents.Kill.Add(id, Killed);
        GameEvents.AreaTick.Add(id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash)
            ? (p, _) => Update(p, missions) : null);
    }

    static uint ObjectId(InstanceState instance, string key) =>
        instance.ContentState.TryGetValue(key, out string? text) && uint.TryParse(text, out uint id) ? id : 0;

    // HeistQuestObjectBase.ot and the standalone planting variants all read these
    // components. Positioned is always first, even on Tibbs2 where it is declared last.
    static QuestObject Object(PlacedTileObject line, bool planted) =>
        new(line.X, line.Y, ["Positioned", "Animated", "BaseEvents", "Transitionable", "MinimapIcon", "InteractionAction",
            "StateMachine"], line.Rotation, line.Z, line.Model, TransitionState: (byte)(planted ? 2 : 1))
        {
            StateMachine = new StateMachineData([0], 0, ["heist_alert"]),
            InteractionFlags = 1, Scale = line.Scale, Flipped = line.Flip,
        };

    public static bool Ready(Player p, HeistContractPlan plan) =>
        plan.Quest is not { } q || p.Layout.Level is { } level
        && (!GrantsItem(plan) || HeistRewards.Objective(p, plan) is { Supported: true }) && HasTarget(level, plan, q);

    static (int X, int Y)? TutorialGoal(ServerLevels.Level level, HeistContractPlan plan)
    {
        int goal = plan.Route.Rooms.TakeWhile(r => r.Reward < 0).Count() - 1;
        if (goal < 0 || goal >= level.Records[plan.Record].Rooms.Count) return null;
        var room = level.Records[plan.Record].Rooms[goal];
        foreach (var point in room.Room.Points)
            if (point.Name.EndsWith("/HeistChestMarker", StringComparison.Ordinal))
            {
                var (x, y, _) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                return (x, y);
            }
        return null;
    }

    static bool HasTarget(ServerLevels.Level level, HeistContractPlan plan, ClientRow q)
    {
        if (q.Index == 0) return TutorialGoal(level, plan) != null;
        if (plan.BossRecord == 0) return Target(level) != null && (q.Index is not (31 or 32)
            || level.RoomObjects.Any(o => o.Type is Prefix + "Kurai2MeetingMarker" or Prefix + "Kurai3MeetingMarker"));
        var bosses = Bosses(q);
        var arena = level.Records[plan.BossRecord];
        for (int i = 0; i < bosses.Length; i++)
        {
            string name = bosses.Length == 1 ? "mapboss" : $"mapboss{i + 1}";
            if (Monsters.Find(bosses[i].ToString()) is not { Supported: true }
                || !arena.Rooms.Any(r => r.Room.Points.Any(pt => pt.Name == name))) return false;
        }
        return bosses.Length > 0;
    }

    static PlacedTileObject? Target(ServerLevels.Level? level) => level?.RoomObjects.FirstOrDefault(o =>
        o.Type.StartsWith(Prefix, StringComparison.Ordinal) && o.Type is not (Prefix + "TullinaFiance"
            or Prefix + "Kurai2MeetingMarker" or Prefix + "Kurai3MeetingMarker"));

    static async Task Create(Player p, PlacedTileObject line, string key, QuestObject obj)
    {
        var instance = p.Instance;
        if (p.Area.Objects.Has(ObjectId(instance, key))) return;
        uint id = instance.World.TakeObjectId();
        if (!instance.ContentState.TryAdd(key, id.ToString())) return;
        if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(line.Type), obj.Blob()),
            $"Heist quest {line.Type} 0x{id:x} at ({line.X}, {line.Y})", wake: true, awaitBirth: false))
            instance.ContentState.TryRemove(key, out _);
    }

    static async Task PlaceTarget(Player p, HeistContractPlan plan)
    {
        if (Target(p.Layout.Level) is not { } line) return;
        var instance = p.Instance;
        if (line.Type == Prefix + "Kurai2MeetingController")
        {
            // Vic Vox is the non-hostile meeting variant here, not the arena boss.
            foreach (var room in HeistTrip.Rooms(p, plan))
                foreach (var point in room.Room.Points)
                {
                    const string actor = "Metadata/Monsters/LeagueHeist/Boss/VicVoxMeeting_";
                    if (point.Name != "unique-" + actor || Monsters.Find(actor) is not { Supported: true } type) continue;
                    var (x, y, angle) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                    await SpawnMonster(p, type, plan.AreaLevel, MonsterRarity.Unique, x, y, friendly: true,
                        instanceOwned: true, nonBlocking: true, rotation: angle, unrisen: false,
                        ownedCurrent: () => instance == p.Instance, ownedAdmission: () => instance.SetState(Vox),
                        owned: (id, m) =>
                        {
                            m.DamageImmune = m.NoRewards = true;
                            instance.ContentState[Vox] = id.ToString();
                        }, ownedKit: []);
                }
            await Create(p, line, Controller, new QuestObject(line.X, line.Y, ["Positioned", "BaseEvents", "StateMachine", "ControlZone"])
            {
                StateMachine = MeetingState(0),
            });
        }
        else await Create(p, line, TargetKey, Object(line, instance.HasState(Planted)));

        foreach (var point in p.Layout.Level!.RoomObjects)
        {
            if (point.Type == Prefix + "TullinaFiance")
                await Create(p, point, Fiance, new QuestObject(point.X, point.Y, ["Positioned", "BaseEvents", "StateMachine"])
                {
                    StateMachine = new StateMachineData([0], 0, ["dialogue"]),
                });
            if (point.Type is Prefix + "Kurai2MeetingMarker" or Prefix + "Kurai3MeetingMarker")
                instance.RememberPosition(Meeting, (point.X, point.Y));
        }
    }

    static async Task Update(Player p, HeistMissionController missions)
    {
        var instance = p.Instance;
        if (p.Paused || p.PlayerLife == 0 || p.Closed || p.LeavingArea
            || Active(instance) is not { } tracker || !HeistTrip.IsOwner(p)) return;
        if (tracker.Plan is null && tracker.Flags.Contains("HeistMissionEnteredWing")
            && HeistTrip.Current(p) is { Quest: not null } current) EnteredWing(p, tracker, current);
        if (tracker.Plan is not { } plan) return;
        if (HeistExtraction.Taken(p, plan))
        {
            // A target that fell to the ground is acquired once its owner picks it up.
            if (!tracker.Flags.Contains("HeistMissionAcquiredObjective") && HeistExtraction.Holding(p, plan))
                await Acquired(p, plan);
            await ShowEscape(p, tracker, plan);
            return;
        }
        if (plan.BossRecord > 0)
        {
            // The last boss may fall to a party member while the leader is absent.
            if (instance.HasState(Defeated) && HeistTrip.WingAt(p) != null) await Take(p, plan, missions);
            return;
        }

        var mission = missions.For(p, plan);
        int alarm = mission.LockdownFinished ? 2 : mission.LockdownActive ? 1 : 0;
        if (alarm != tracker.Alarm)
        {
            tracker.Alarm = alarm;
            await Track(p, alarm == 1 ? "HeistMissionAlarm" : "HeistMissionLockdown");
        }
        if (alarm == 2 || p.Instance != instance || tracker.Goal is not { } goal) return;
        var at = p.Walk.Position(AreaTime(p));
        bool Close((int X, int Y) position, int distance)
        {
            int dx = position.X - at.X, dy = position.Y - at.Y;
            return dx * dx + dy * dy <= distance * distance;
        }
        if (instance.RememberedPosition(Meeting) is { } marker)
        {
            if (HeistTrip.WingAt(p)?.WingIndex != plan.WingIndex) return;
            await MeetingTick(p, tracker, plan, marker, Close(marker, 15), alarm != 0, missions);
        }
        else if (Close(goal, 20))
        {
            tracker.Goal = null;
            await Track(p, "HeistMissionReachedObjective");
        }
    }

    static async Task<bool> Interact(Player p, uint id, double at, HeistMissionController missions)
    {
        var instance = p.Instance;
        if (id == 0 || ObjectId(instance, TargetKey) != id || HeistTrip.WingAt(p) is not { Quest: { } q } plan
            || Target(p.Layout.Level) is not { } line) return false;
        if (!HeistTrip.IsOwner(p))
        {
            await PlayerOf(p).Tell("Only the Heist leader can complete the objective.");
            return true;
        }
        if (!await WorldOf(p).WalkUpTo(line.X, line.Y, 6, at)
            || instance != p.Instance || p.PlayerLife == 0 || p.LeavingArea || p.Closed
            || HeistTrip.WingAt(p) != plan || HeistExtraction.Taken(p, plan)
            || missions.For(p, plan).LockdownFinished) return true;

        if (q.IntOrNull("BaseItemTypesKey") is int plant && !instance.HasState(Planted))
        {
            if (Carried(p, plant) is not { } item || ItemsOf(p).Remove(Bag, item.Id) is null)
            {
                await PlayerOf(p).Tell($"You need {ItemsFor(p).Row(plant)?.Name}.");
                return true;
            }
            instance.SetState(Planted);
            await Removed(p, item, Flag(q, "HaveObjective2"));
            if (q.IntOrNull("HaveObjective") != null)
            {
                // Findings for Fidium exchanges two different items at the same desk.
                await Track(p, "HeistDarnawPapersPlanted");
                await PlayerOf(p).Tell("You planted Admiral Darnaw's Papers. Take the Fleet Orders.");
                return true;
            }
            if (ObjectId(instance, Fiance) is uint fiance and > 0)
                await SendWorldRecord(p, fiance, InstanceEntities.StateMachineUpdate(fiance, 2,
                    new StateMachineData([2], 0, ["dialogue"])), "Heist returned Tullina's ring");
        }
        // The objective falls beside its object, on the player's side, for the owner to pick up.
        var (px, py) = p.Walk.Position(AreaTime(p));
        double dx = px - line.X, dy = py - line.Y, length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        await Take(p, plan, missions, p.Layout.Near((line.X + (int)Math.Round(dx / length * 8), line.Y + (int)Math.Round(dy / length * 8))));
        return true;
    }

    static async Task Take(Player p, HeistContractPlan plan, HeistMissionController missions, (int X, int Y)? drop = null)
    {
        if (await HeistExtraction.Take(p, plan, -1, drop: drop) is not { } acquisition) return;
        try
        {
            await acquisition.Present(p, plan);
            await HeistJobs.SayCrew(p, plan, HeistJobs.TargetLine);
            if (ObjectId(p.Instance, TargetKey) is uint target and > 0)
                await SendWorldRecord(p, target, InstanceEntities.TransitionableUpdate(target, 3, 2), "Heist quest objective completed");
            if (acquisition.Dropped is null) await Acquired(p, plan);
        }
        finally { await missions.RaiseAlert(p, plan, 1, target: true); }
    }

    static int[] Bosses(ClientRow q) => ClientTables.Table("WorldAreas")[q.Int("WorldAreasKey")].Ints("Bosses_MonsterVarietiesKeys");

    const string Defeated = "Heist.quest.defeated";

    static string Boss(int row) => $"Heist.quest.boss.{row}";

    static async Task Arena(Player p, HeistContractPlan plan, ClientRow q)
    {
        var record = p.Layout.Level!.Records[plan.BossRecord];
        var at = p.Walk.Position(AreaTime(p));
        if (at.X < record.X * 23 || at.X >= (record.X + record.W) * 23
            || at.Y < record.Y * 23 || at.Y >= (record.Y + record.H) * 23) return;
        var instance = p.Instance;
        if (HeistTrip.IsOwner(p)) await Track(p, "IsBossHeist", "HeistMissionSeenBoss");
        var rows = Bosses(q);
        for (int i = 0; i < rows.Length; i++)
        {
            string slot = Boss(rows[i]);
            if (instance.HasState(slot) || Monsters.Find(rows[i].ToString()) is not { Supported: true } type) continue;
            string name = rows.Length == 1 ? "mapboss" : $"mapboss{i + 1}";
            foreach (var room in record.Rooms)
            {
                if (room.Room.Points.FirstOrDefault(pt => pt.Name == name) is not { } point) continue;
                var (x, y, angle) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                await SpawnMonster(p, type, plan.AreaLevel, MonsterRarity.Unique, x, y, unrisen: false,
                    rotation: angle, instanceOwned: true, ownedCurrent: () => p.Instance == instance,
                    ownedKit: BossActions(p, type, plan.AreaLevel),
                    shape: o => o with { ActorStance = OpeningStance(type.Row) },
                    ownedAdmission: () => instance.SetState(slot),
                    owned: (id, _) => instance.ContentState[slot] = id.ToString());
                break;
            }
        }
    }

    // Commit the gate before another hit in the same projectile or minion
    // batch. The owner's area tick delivers the objective, even after re-entry.
    static void Killed(KillContext kill)
    {
        var p = kill.Player;
        var m = kill.Monster;
        if (m.Rarity != MonsterRarity.Unique || m.Variety is not { Row: var row } || m.ObjectId == 0
            || HeistTrip.Current(p) is not { BossRecord: > 0, Quest: { } q } plan
            || ObjectId(p.Instance, Boss(row)) != m.ObjectId || HeistExtraction.Taken(p, plan)
            || !p.Instance.SetState(Boss(row) + ".defeated")) return;
        if (row is Vic or Vinny) MarkSurvivor(p, row, plan);
        if (Bosses(q).All(r => p.Instance.HasState(Boss(r) + ".defeated")))
            p.Instance.SetState(Defeated);
    }
}
