using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    internal const int KuraiExecute = 11652;

    // Only the surviving twin is executed. The exported skill has a six
    // second cast, but no health gate. Reserve the last 1% for that action.
    static void MarkSurvivor(Player p, int slain, HeistContractPlan plan)
    {
        uint other = ObjectId(p.Instance, Boss(slain == Vic ? Vinny : Vic));
        uint kurai = HeistWingGuards.CompanionId(p, plan, 10);
        using (ProjectileMutation(p))
            if (p.Area.Monsters.TryGetValue(other, out var survivor) && !survivor.Dead
                && p.Area.Monsters.TryGetValue(kurai, out var actor) && !actor.Dead
                && actor.SkillIds.Any(s => s.Effect == KuraiExecute))
                survivor.LifePhases ??= new([1]);
    }

    sealed partial class Fight
    {
        const int FireRing = 11633, IcePrison = 11632, Snipe = 11614;
        double swapAt;
        readonly HashSet<uint> totems = [];
        readonly Dictionary<uint, PlacedTileObject> ice = [];

        async Task<bool> Execution()
        {
            if (boss.LifePhases is not { } phase) return false;
            using (ProjectileMutation(p))
                if (phase.Completed == 0 && !phase.Active && !phase.Begin(boss.Life, boss.MaxLife)) return false;
            // The deadline belongs to the monster, so a hot reload or a new
            // party runner can finish the same execution without replaying it.
            bool started = boss.KitReadyAt.TryGetValue(KuraiExecute, out double end);
            var plan = HeistTrip.Current(p)!;
            uint id = HeistWingGuards.CompanionId(p, plan, 10);
            p.Area.Monsters.TryGetValue(id, out var kurai);
            if (!started && kurai is { Dead: false } && kurai.SkillIds.FirstOrDefault(s => s.Effect == KuraiExecute).Id is > 0 and var skill)
            {
                double seconds = Cast(KuraiExecute);
                Delay(KuraiExecute, seconds);
                var at = Here;
                var pos = p.Layout.Near((at.X, at.Y - 5));
                boss.ScriptHeld = true;
                kurai.BusyUntil = now + seconds;
                kurai.ActionGeneration++;
                kurai.Walk.Teleport(pos.X, pos.Y, now);
                await Clear();
                await SetMonsterStateAsync(p, Id, boss, [("get_executed", 1), ("arrow_visible", 0)]);
                await Perform(SkillsFor(p).ActionSkillId("ChangeToStance3Immediate") ?? 0, seconds, at);
                await Pose(2);
                await SendWorldRecord(p, id, InstanceProtocol.Teleport(id, pos.X, pos.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    "Kurai approaches the surviving twin");
                await SendWorldRecord(p, id, InstanceProtocol.ActionStartedNow(id, pos.X, pos.Y, at.X, at.Y, skill,
                    kurai.NextSequence(), 0x0800, Id), "Kurai executes the surviving twin");
                return true;
            }
            if (started && now < end) return true;
            var credit = Party.FirstOrDefault(member => member.Instance == instance && !member.Closed
                && !member.LeavingArea && member.PlayerLife > 0);
            if (credit == null) return true;
            if (kurai is { Dead: false }) await SetMonsterStateAsync(p, id, kurai, "bloodied", 1);
            await State("bloodied", 1);
            if (!Current || credit.Instance != instance) return true;
            using (ProjectileMutation(p))
            {
                boss.ScriptHeld = false;
                phase.Finish();
            }
            // Resolve the normal shared kill and quest drop, including when
            // the leader has gone offline. Retry a failed delivery next tick.
            await HitMonsterFromSource(credit, Id, boss, (int)Math.Min(int.MaxValue, boss.Life + (long)MonsterEnergyShieldOf(boss).Current + 1),
                "HeistKuraiExecute", playerSource: false);
            return true;
        }

        async Task Equip(bool axes)
        {
            // HeistTwinsBase.ot weapon_type 1/2. Snipe and RainOfArrows
            // exist only under stance2 in both actors' ACTs.
            int weapon = axes ? 1 : 2;
            Allow(axes, 519, 521, 11623, 11626, 11646, 11647);
            Allow(!axes, 11614);
            Allow(!axes && !State("enrage"), 11610, 11611);
            Allow(!axes && State("enrage"), 11612, 11613);
            await SetMonsterStateAsync(p, Id, boss, [("weapon_type", weapon), ("arrow_visible", axes ? 0 : 1)]);
            await Stance(weapon, 1);
            swapAt = now + Cooldown(Snipe);
        }

        async Task Twins()
        {
            int other = row == Vic ? Vinny : Vic;
            bool axes = boss.States?.TryGet("weapon_type", out var weapon) == true && weapon == 1;
            if (!State("enrage") && instance.HasState(Boss(other) + ".defeated"))
            {
                await State("enrage", 1);
                if (!axes)
                {
                    Allow(false, 11610, 11611);
                    Allow(true, 11612, 11613);
                }
            }
            if (now >= swapAt)
            {
                await Equip(!axes);
                return;
            }
            int attack = row == Vic ? FireRing : IcePrison;
            if (axes || !Ready(attack)) return;
            Cell centre = Target();
            await Start(attack, centre);
            int summon = row == Vic ? 11642 : 11643;
            int count = GolemData.Skill(SkillsFor(p), summon, boss.Level).Stats.GetValueOrDefault(Stat.NumberOfMonstersToSummon);
            totems.RemoveWhere(id => !p.Area.Monsters.TryGetValue(id, out var monster) || monster.Dead);
            for (int i = totems.Count; i < count; i++)
            {
                var at = p.Layout.Near(Offset(Here, i * Math.Tau / count, 12));
                if (await Summon(row == Vic ? 8799 : 8800, at, autonomous: true) is { } totem) totems.Add(totem.ObjectId);
            }
            if (row == Vic) await Fire(centre);
            else await Prison(centre);
        }

        async Task Fire(Cell centre)
        {
            // One segment per HeistTwinsSpawnFireRingVicGT1..6.
            var ring = new List<(uint Id, Cell At)>();
            var states = new StateMachineData([0, 1], 0, ["despawn", "flame_intensity"]);
            for (int i = 0; i < 6; i++)
            {
                var at = Offset(centre, i * Math.Tau / 6, 14);
                uint id = await Object("VicVoxFireWall", at, states);
                if (id == 0) continue;
                ring.Add((id, at));
                await Animate(id, 7);
            }
            After(.75, async () =>
            {
                foreach (var segment in ring) await Animate(segment.Id, 5);
            });
            After(Cast(FireRing), async () =>
            {
                await Hit(11648, pos => ring.Any(s => Dist(s.At, pos) <= 8));
                foreach (var segment in ring)
                {
                    await Change(segment.Id, states.Set("flame_intensity", 2), 4);
                    await Animate(segment.Id, 6);
                }
                After(.5, async () =>
                {
                    foreach (var segment in ring)
                    {
                        await Change(segment.Id, states.Set("despawn", 1), 4);
                        await Animate(segment.Id, 4);
                        After(1.333, () => Remove(segment.Id));
                    }
                });
            });
        }

        async Task Prison(Cell centre)
        {
            uint marker = await Object("VinnyVoxIcePrisonMarker", centre, new([0], 0));
            if (marker == 0) return;
            await Animate(marker, 12);
            After(.183, () => Animate(marker, 11));
            After(1, async () =>
            {
                await Animate(marker, 10);
                After(1, () => Remove(marker));
                var state = new StateMachineData([0, 0], 0, ["despawn", "explode"]);
                for (int i = 0; i < 10; i++)
                {
                    double angle = i * Math.Tau / 10;
                    var at = Offset(centre, angle, 10);
                    var tile = new PlacedTileObject(BossPath + "VinnyVoxIceWall", "", at.X, at.Y, (float)angle, 0);
                    uint id = await Object("VinnyVoxIceWall", at, state, (float)angle);
                    if (id == 0) continue;
                    ice[id] = tile;
                    HeistBarriers.Block(p, id, tile, 3, true, party: true);
                    await Animate(id, 16);
                    After(.333, () => Animate(id, 15));
                }
                await Blast(11649, centre, 10);
                After(Cast(IcePrison), async () =>
                {
                    foreach (var (id, tile) in ice)
                    {
                        HeistBarriers.Block(p, id, tile, 3, false, party: true);
                        await Change(id, state.Set("explode", 1).Set("despawn", 1));
                        await Animate(id, 14);
                        After(1, () => Remove(id));
                    }
                    // The walls constitute one blast, never ten overlapping hits.
                    await Hit(11657, pos => ice.Values.Any(t => Dist(pos, (t.X, t.Y)) <= 6));
                    ice.Clear();
                });
            });
        }
    }
}
