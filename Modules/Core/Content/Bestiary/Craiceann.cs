using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Bestiary;

/// <summary>The Cove's burrow and summon cycle supplements the regular melee, slam, charge and rockstorm kit.</summary>
static class Craiceann
{
    internal const string Boss = "Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss";
    const string Path = "Metadata/Terrain/Leagues/Bestiary/CreatureBosses/Crab/Objects/CrabPath";
    const int Burrow = 9413, Roar = 7920, Summon = 3468;

    sealed class Cycle(uint id, SpawnedMonster boss)
    {
        public readonly uint Id = id;
        public readonly SpawnedMonster Boss = boss;
        public bool WasNonBlocking;
        public int Action;
        public double BusyUntil;
        public uint RoarEffect;
        public double Next;
        public double Emerge;
        public double RoarUntil;
        public double SummonAt;
        public int PathIndex;
        public (int X, int Y) Target;
    }

    static readonly ConditionalWeakTable<GameArea, Cycle> Cycles = new();

    // The effect belongs to the area and outlives a removed monster or a change of runner.
    static void EndRoar(GameArea area, Cycle cycle)
    {
        if (cycle.RoarEffect == 0) return;
        uint effect = cycle.RoarEffect;
        cycle.RoarEffect = 0;
        area.Delta.RemoveSharedObject(effect, InstanceProtocol.RemoveObject(effect), "0x02bd Craiceann roar ends");
    }

    static void Cancel(GameArea area, Cycle cycle, double now)
    {
        EndRoar(area, cycle);
        var boss = cycle.Boss;
        if (cycle.Emerge > 0)
        {
            boss.NonBlocking = cycle.WasNonBlocking;
            if (boss.ActionGeneration == cycle.Action) boss.Walk.StopAt(now);
        }
        if (cycle.BusyUntil > now && boss.BusyUntil == cycle.BusyUntil) boss.BusyUntil = now;
        cycle.Emerge = cycle.SummonAt = cycle.Next = 0;
    }

    public static void Clear()
    {
        foreach (var (area, cycle) in Cycles)
        {
            if (cycle.Emerge == 0 && cycle.SummonAt == 0 && cycle.RoarEffect == 0) continue;
            if (area.Driven) area.Defer(a => Cancel(a, cycle, a.Time));
            else Cancel(area, cycle, area.Time);
        }
        Cycles.Clear();
    }

    public static async Task Tick(Player p)
    {
        if (!CurrentGameWork || p.Paused || p.Closed || p.LeavingArea || !IsMonsterRunner(p)) return;
        var area = p.Area;
        double now = AreaTime(p);
        if (Cycles.TryGetValue(area, out var cycle)
            && !ReferenceEquals(area.Monsters.GetValueOrDefault(cycle.Id), cycle.Boss))
        {
            Cancel(area, cycle, now);
            Cycles.Remove(area);
            cycle = null;
        }
        if (cycle is null)
        {
            var found = area.Monsters.FirstOrDefault(pair => pair.Value.Variety?.Id == Boss);
            if (found.Value is null) return;
            cycle = new(found.Key, found.Value);
            Cycles.Add(area, cycle);
            // A saved area or a reloaded module may retain the sand state even on a dead body.
            if (cycle.Boss.States is { } states && states.IndexOf("generic1") is >= 0 and var index
                && states.SharedStates[index] == 2) await BurrowState(p, cycle.Id, cycle.Boss, 0);
        }
        var (id, boss) = (cycle.Id, cycle.Boss);
        if (now >= cycle.RoarUntil) EndRoar(area, cycle);
        bool held = boss.Dead || boss.Life == 0 || boss.ScriptHeld || boss.Invulnerable || boss.Asleep;
        if ((cycle.Emerge > 0 || cycle.SummonAt > 0) && (held || boss.ActionGeneration != cycle.Action))
        {
            bool underground = cycle.Emerge > 0;
            Cancel(area, cycle, now);
            if (underground) await BurrowState(p, id, boss, 0);
            return;
        }
        if (held) { cycle.Next = 0; return; }
        var skills = SkillsFor(p);
        double Cooldown(int effect) => skills.CooldownMs(effect, skills.MaxLevelAt(effect, boss.Level)) / 1000d;
        bool CanEmerge((int X, int Y) cell) => p.Layout.WalkableFor(cell.X, cell.Y, 0) && !p.Barrier.Contains(cell);
        if (cycle.Emerge > 0)
        {
            if (now < cycle.Emerge) return;
            if (!CanEmerge(cycle.Target))
            {
                Cancel(area, cycle, now);
                await BurrowState(p, id, boss, 0);
                return;
            }
            cycle.Emerge = 0;
            boss.NonBlocking = cycle.WasNonBlocking;
            boss.Walk.Teleport(cycle.Target.X, cycle.Target.Y, now);
            await SendWorldRecord(p, id, InstanceProtocol.Teleport(id, cycle.Target.X, cycle.Target.Y,
                worldZ: InstanceProtocol.FollowTerrainZ), $"0x01b7 Craiceann emerges at {cycle.Target}");
            await BurrowState(p, id, boss, 0);
            cycle.RoarUntil = now + skills.CastTimeMs(Roar) / 1000d;
            cycle.SummonAt = cycle.RoarUntil + skills.CastTimeMs(Summon) / 1000d;
            boss.BusyUntil = cycle.BusyUntil = cycle.SummonAt + MonsterAiCadence.StepSeconds + p.LockstepActionTail;
            var roar = ClientTables.TableOrEmpty("MiscAnimated").FirstOrDefault(r => r.Text("Id") == "BestiaryCrabBossRoar");
            if (roar.Table != null && roar.Text("AOFile") is { Length: > 0 } model)
            {
                uint effect = p.TakeObjectId();
                var create = InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(BestiaryEffects.EffectType),
                    BestiaryEffects.EffectBody(cycle.Target, 0, model));
                area.Delta.Add(effect, create, "0x02bb Craiceann roar", AreaDelta.Kind.Create);
                cycle.RoarEffect = effect;
            }
            return;
        }
        // A runner handoff resets aggro while the next view reacquires its targets.
        if (cycle.SummonAt > 0 && now < cycle.SummonAt) return;
        if (!boss.Aggro)
        {
            cycle.SummonAt = cycle.Next = 0;
            return;
        }
        if (now < boss.FlinchUntil || MonsterActionFactor(boss, now) <= 0) return;
        if (cycle.SummonAt > 0)
        {
            cycle.SummonAt = 0;
            await SummonWave(p, id, boss);
            return;
        }
        if (cycle.Next == 0) cycle.Next = now + Cooldown(Burrow);
        if (now < cycle.Next || now < boss.BusyUntil || p.Layout.Level is not { } level) return;

        // ESTIMATED: one burrow per roar cooldown. The four named paths have no ordered waypoint index.
        // Pick a nearby marker on the next path, leaving the generic kit in charge between cycles.
        cycle.Next = now + Math.Max(Cooldown(Roar), Cooldown(Burrow));
        string path = Path + (1 + cycle.PathIndex++ % 4);
        var from = boss.Walk.Position(now);
        var destination = level.RoomObjects.Where(o => o.Type == path)
            .Select(o => p.Layout.Near((o.X, o.Y))).Where(CanEmerge)
            .Select(to => (Cell: to, Distance: double.Hypot(to.X - from.X, to.Y - from.Y)))
            .Where(o => o.Distance >= 12).OrderBy(o => o.Distance).FirstOrDefault();
        if (destination.Distance == 0) return;
        cycle.Target = destination.Cell;
        double duration = Math.Clamp(destination.Distance / Math.Max(1, boss.Walk.Speed), 0.5, 2.5);
        cycle.Emerge = now + duration;
        // Keep the ordinary AI from starting a swing on the frame the phase expires.
        boss.BusyUntil = cycle.BusyUntil = cycle.Emerge + MonsterAiCadence.StepSeconds;
        cycle.Action = ++boss.ActionGeneration;
        boss.ClientChase = null;
        boss.ClientSwingAt = null;
        boss.Leg = null;
        cycle.WasNonBlocking = boss.NonBlocking;
        boss.NonBlocking = true;
        boss.Walk.Order(cycle.Target.X, cycle.Target.Y, now);
        await BurrowState(p, id, boss, 2);
        await SendWorldRecord(p, id, InstanceProtocol.ActionStarted(id, from.X, from.Y, cycle.Target.X, cycle.Target.Y,
            0x2909, p.Connection.LockstepClient ? boss.NextSequence() : p.NextActionSequence(), p.MonsterOrderFlags),
            $"0x01ab Craiceann {path} from {from} to {cycle.Target}");
    }

    // NessaCrabSpiritBoss.ot removes collision during sand travel. Immunity can belong to Einhar's net.
    static Task BurrowState(Player p, uint id, SpawnedMonster boss, int value) =>
        SetMonsterStateAsync(p, id, boss, "generic1", value, $"0x02bc Craiceann generic1={value}");

    static async Task SummonWave(Player p, uint id, SpawnedMonster boss)
    {
        var skills = SkillsFor(p);
        var stats = skills.EffectStats(Summon, skills.MaxLevelAt(Summon, boss.Level));
        int count = stats.FirstOrDefault(s => s.Item1 == Stat.NumberOfMonstersToSummon).Item2;
        if (count <= 0 || p.Area.Monsters.Values.Any(Alive) || p.Area.DormantMonsters.Values.Any(Alive)) return;
        bool Alive(SpawnedMonster child) => child.SummonerId == id && !child.Dead && child.Life > 0;
        // ESTIMATED: SummonedSpecificMonsters 330 has no variety. Use the Cove pack's three spirit boss minions.
        var pack = ClientTables.TableOrEmpty("MonsterPacks").FirstOrDefault(r => r.Text("Id") == "BestiaryLeague_CrabBoss-miscpack");
        if (pack.Table is null) return;
        var choices = ClientTables.TableOrEmpty("MonsterPackEntries")
            .Where(r => r.IntOrNull("MonsterPacksKey") == pack.Index)
            .Select(r => Monsters.Find(r.Int("MonsterVarietiesKey")))
            .Where(v => v is { Supported: true } && v.Id.Contains("CrabSpiritBossMinion", StringComparison.Ordinal))
            .Select(v => v!.Row).ToArray();
        if (choices.Length == 0) return;
        await MonsterSummon(p, id, boss, new SkillCatalog.MonsterSummonInfo(choices[0], count, 0, NoRewards: true,
            skills.CastTimeMs(Summon) / 1000d, 0)
        {
            Groups = [new SkillCatalog.SummonGroup(count, choices)],
            PlacementRadiusPercent = stats.FirstOrDefault(s => s.Item1 == Stat.SummonSpecificMonstersRadiusPlusPct).Item2,
            Limit = count,
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
        });
    }
}
