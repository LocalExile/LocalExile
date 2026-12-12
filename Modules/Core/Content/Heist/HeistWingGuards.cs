using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

static class HeistWingGuards
{
    // Gianna adds the same zero-byte component the regular NPC serializer accepts.
    static HeistWingGuards() =>
        MonsterObject.AllowExtraFor("Brackets", "Metadata/Monsters/LeagueHeist/NPCAllies/NPCAlliesBase");

    sealed record Guard(string Slot, MonsterCatalog.Variety Type, int X, int Y, MonsterRarity Rarity);

    // The room points name groups, but MonsterGroupEntries only carries the group row.
    // Repeated varieties are intentional (e.g. two each of the common Templar guards).
    static MonsterCatalog.Variety? Post(string marker, Random random)
    {
        int group = marker switch
        {
            "monstergroup::HeistTemplarRegularGuards" => 107,
            "monstergroup::HeistScienceHighValueGuards" => 108,
            "monstergroup::HeistScienceRegularGuards" => 109,
            "monstergroup::HeistThugHighValueGuards" => 110,
            "monstergroup::HeistThugRegularGuards" => 111,
            "monstergroup::HeistScienceHighValueGuardsBench" => 112,
            "monstergroup::HeistScienceRegularGuardsBench" => 113,
            "monstergroup::HeistRobotClockworkGolems" => 114,
            "monstergroup::HeistRobotTotems" => 115,
            "monstergroup::HeistRobotEliteGuards" => 116,
            _ => -1
        };
        if (group < 0)
            // Direct room posts only. Bosses, drones summoned by skills and
            // alternate-area variants share this folder but are not guard posts.
            return marker is "Metadata/Monsters/LeagueHeist/Robot/RobotClockworkGolem"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotClockworkGolemCold"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotDrone"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotForgeHoundElite"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotMannequin"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotSkitterbot"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotStormcallerGolemElite"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotTotem"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotTotemCold"
                    or "Metadata/Monsters/LeagueHeist/Military/MilitaryCaster1EliteGuard"
                    or "Metadata/Monsters/LeagueHeist/Military/MilitaryMelee4EliteGuard" ? Monsters.Find(marker) : null;
        var entries = ClientTables.Table("MonsterGroupEntries").By("MonsterGroupNamesId")[group];
        int count = entries.Count();
        return count == 0 ? null : Monsters.Find(entries.ElementAt(random.Next(count)).Int("MonsterVarietiesKey").ToString());
    }

    static List<PackCatalog.Pack> Patrols(HeistContractPlan plan)
    {
        int area = plan.Biome;
        string faction = ClientTables.Table("HeistAreas")[area].Text("Id") switch
        {
            "Bunker" or "Courts" or "Mansion" => "military",
            "Mines" or "Sewers" => "thug",
            "Dungeon" or "Library" => "science",
            "Reliquary" or "RobotTunnels" => "robot",
            _ => ""
        };
        var packs = ClientTables.Table("MonsterPacks");
        var patrols = new List<PackCatalog.Pack>();
        foreach (var row in ClientTables.Table("HeistPatrolPacks"))
        {
            var pack = packs[row.Int("MonsterPacksKey")];
            if (plan.AreaLevel >= pack.Int("MinLevel") && plan.AreaLevel <= pack.Int("MaxLevel")
                && pack.Text("Id") is { } id && id.StartsWith($"heist-patrol-{faction}-", StringComparison.Ordinal)
                && Packs.Find(id) is { } patrol) patrols.Add(patrol);
        }
        return patrols;
    }

    static IEnumerable<Guard> Guards(Player player, HeistContractPlan plan, bool lockdown)
    {
        var rooms = HeistTrip.Rooms(player, plan);
        var random = new Random(unchecked((int)plan.Seed) ^ (plan.WingIndex << 8) ^ (lockdown ? 1 : 0));
        var patrols = Patrols(plan);
        for (int i = 1; i < rooms.Count; i++)
        {
            var room = rooms[i];
            if (!lockdown)
            {
                int n = 0;
                foreach (var point in room.Room.Points)
                {
                    if (Post(point.Name, random) is not { Supported: true } type) continue;
                    var (x, y, _) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                    yield return new($"Heist.post.{plan.WingIndex}.{i}.{n++}", type, x, y, MonsterRarity.Normal);
                }
            }

            // Patrol density and the alarm wave are estimates. Keep both off the
            // entrance and side branches. Reinforce the path back to the exit.
            if (patrols.Count == 0 || plan.Route.Rooms[i].Reward >= 0) continue;
            int cx = (room.X * 2 + room.Width) * 23 / 2, cy = (room.Y * 2 + room.Height) * 23 / 2;
            if (lockdown && HeistTrip.Door(player, plan, i) is { } door)
            {
                cx = door.X + Math.Clamp(cx - door.X, -14, 14);
                cy = door.Y + Math.Clamp(cy - door.Y, -14, 14);
            }
            int member = 0;
            var pack = patrols[random.Next(patrols.Count)];
            Guard At(MonsterCatalog.Variety type, MonsterRarity rarity)
            {
                int slot = member++;
                int x = cx + (slot % 3 - 1) * 7, y = cy + (slot / 3 - 1) * 7;
                return new($"Heist.patrol.{plan.WingIndex}.{lockdown}.{i}.{slot}", type, x, y, rarity);
            }
            foreach (var (row, count) in pack.FixedEntries)
                if (Monsters.Find(row.ToString()) is { Supported: true } type)
                    for (int j = 0; j < count; j++) yield return At(type, MonsterRarity.Normal);
            if (pack.BossVarieties.Count == 0 || random.Next(100) >= pack.BossChance) continue;
            for (int j = 0; j < pack.BossCount; j++)
                if (Monsters.Find(pack.BossVarieties[random.Next(pack.BossVarieties.Count)].ToString()) is { Supported: true } boss)
                    yield return At(boss, pack.UniqueBossPack ? MonsterRarity.Unique : MonsterRarity.Rare);
        }
    }

    static string CompanionSlot(HeistContractPlan plan, byte hired) => $"Heist.rogue.{plan.WingIndex}.{hired}";

    public static uint CompanionId(Player p, HeistContractPlan plan, byte hired) =>
        p.Instance.ContentState.TryGetValue(CompanionSlot(plan, hired), out var value) && uint.TryParse(value, out uint id)
            ? id : 0;

    static async Task Companion(Player player, HeistContractPlan plan, byte hired)
    {
        var instance = player.Instance;
        string slot = CompanionSlot(plan, hired);
        if (instance.HasState(slot)) return;
        int row = ClientTables.Table("HeistNPCs")[hired].Int("MonsterVarietiesKey");
        if (Monsters.Find(row.ToString()) is not { Supported: true } type) return;
        var skills = SkillsFor(player);
        var kit = BossKits.KitFromEffects(player, type, plan.AreaLevel, type.GrantedEffects ?? []);
        // Door animations and objective-only effects can deal damage too.
        var strike = kit.FirstOrDefault(k => !k.Attack.Damage.IsZero
            && skills.EffectId(k.Effect)?.StartsWith("EAA", StringComparison.Ordinal) != true);
        var at = player.Layout.Near(player.Walk.Position(AreaTime(player)));
        await SpawnMonster(player, type, plan.AreaLevel, MonsterRarity.Normal, at.X, at.Y, friendly: true, unrisen: false,
            instanceOwned: true, nonBlocking: true, ownedCurrent: () => ReferenceEquals(instance, player.Instance),
            ownedAdmission: () => instance.SetState(slot),
            owned: (id, m) =>
            {
                m.AlliedFighter = strike is not null;
                m.Aggro = true;
                m.DamageImmune = true;
                m.NoRewards = true;
                instance.ContentState[slot] = id.ToString();
            },
            ownedKit: strike is null ? [] : [strike with { Attack = strike.Attack with { SkillId = 0x4000 } }]);
    }

    // The introduction and the wing are disconnected. Use the same follow limits
    // as Einhar. Only the instance runner moves the rogue, even if the signer leaves.
    public static async Task Follow(Player player, double dt)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)
            || HeistTrip.Current(player) is not { } run) return;
        await HeistJobs.Tick(player);
        if (player.Frames.MemberCount == 1)
        {
            if (player.PlayerLife > 0 && HeistTrip.WingAt(player) is { } wing)
                await FollowCrew(player, player, wing);
            return;
        }
        var party = player.Frames.Players();
        foreach (var plan in run.Wings)
        {
            Player? leader = null;
            foreach (var member in party)
            {
                if (member.PlayerLife == 0 || member.LeavingArea || member.Closed
                    || HeistTrip.WingAt(member)?.WingIndex != plan.WingIndex) continue;
                leader ??= member;
                if (HeistTrip.IsOwner(member)) { leader = member; break; }
            }
            if (leader is not null) await FollowCrew(player, leader, plan);
        }
    }

    static async Task FollowCrew(Player player, Player leader, HeistContractPlan plan)
    {
        foreach (byte hired in plan.Wing.Crew)
            await FollowRogue(player, leader, CompanionId(player, plan, hired));
    }

    static async Task FollowRogue(Player player, Player leader, uint id)
    {
        var instance = player.Instance;
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) return;
        double now = AreaTime(player);
        if (now < ally.BusyUntil || player.Minions.Attacks.ContainsKey(id)) return;
        ally.Aggro = true;
        var from = ally.Walk.Position(now);
        var at = leader.Walk.Position(now);
        int dx = at.X - from.X, dy = at.Y - from.Y;
        int dist2 = dx * dx + dy * dy;
        if (dist2 <= 50 * 50) return;
        bool jump = dist2 > 120 * 120;
        if (!jump && (ally.Walk.Moving(now) || MinionTargetLocked(player, id, ally, from, at, now) is not null)) return;
        var to = player.Layout.Near(at);
        if (!player.Layout.WalkableFor(to.X, to.Y, 0)) return;
        await SendWorldRecord(player, id, () =>
        {
            if (!ReferenceEquals(instance, player.Instance) || ally.Dead || player.LeavingArea) return null;
            ally.LastTarget = null;
            if (jump)
            {
                ally.Walk.Teleport(to.X, to.Y, now);
                return InstanceProtocol.Teleport(id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ);
            }
            ally.Walk.Order(to.X, to.Y, now);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, player.MonsterOrderFlags);
        }, $"Heist rogue 0x{id:x} follows to ({to.X}, {to.Y})");
    }

    // Update both existing sentries and the escape patrols. Keep the replay
    // origin in sync for a later viewer, just as the Legion reveal does.
    public static async Task Alert(Player player, HeistContractPlan plan, bool abandoned = false)
    {
        var instance = player.Instance;
        var companions = plan.Wing.Crew.Select(r => CompanionId(player, plan, r)).ToHashSet();
        foreach (var (id, monster) in player.Area.Monsters.ToArray())
        {
            if (instance != player.Instance || player.LeavingArea) return;
            if (monster.Dead || (monster.States ?? monster.Variety?.StateMachine) is not { } states) continue;
            if (!companions.Contains(id) && (abandoned || HeistTrip.WingAt(player, monster.Walk.Position(AreaTime(player)))?.WingIndex != plan.WingIndex))
                continue;
            if (!abandoned && (!states.TryGet("heist_alert", out int alarm) || alarm == 1)) continue;
            int component = monster.Variety?.ComponentsOrBase.ToList().IndexOf("StateMachine") ?? -1;
            if (component < 0) continue;
            states = abandoned ? states.Set("abandoned", 1) : states.Set("heist_alert", 1);
            if (!abandoned && states.TryGet("is_robot", out int robot) && robot == 1)
                states = states.Set("fight", 2).Set("bot_buff", 2);
            monster.States = states;
            if (instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
            await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)component, states), null);
        }
    }

    public static async Task Populate(Player player, HeistContractPlan plan, bool lockdown)
    {
        var instance = player.Instance;
        bool Current() => !player.Closed && !player.LeavingArea && ReferenceEquals(instance, player.Instance);
        if (!Current()) return;
        if (!lockdown)
            foreach (byte hired in plan.Wing.Crew)
                await Companion(player, plan, hired);
        if (!Current()) return;
        // Only mark a slot on actual admission, under the same world gate that
        // checks current. Kills stay dead and a new host can finish a partial wave.
        async Task Spawn(Guard guard)
        {
            bool Available() => Current() && !instance.HasState(guard.Slot);
            if (!Available()) return;
            var (x, y) = player.Layout.Validated((guard.X, guard.Y));
            if (Math.Abs(x - guard.X) > 20 || Math.Abs(y - guard.Y) > 20) return;
            await SpawnEncounterMonster(player, guard.Type, plan.AreaLevel, guard.Rarity, x, y,
                MonsterModSet.None, Available, _ => instance.SetState(guard.Slot));
        }
        using (HoldMonstersRemaining(player))
        {
            var guards = Guards(player, plan, lockdown);
            if (player.Connection.LockstepClient) await Task.WhenAll(guards.Select(Spawn));
            else foreach (var guard in guards) await Spawn(guard);
        }
        if (Current() && lockdown) await Alert(player, plan);
        if (Current()) await SendRemainingMonsters(player);
    }
}
