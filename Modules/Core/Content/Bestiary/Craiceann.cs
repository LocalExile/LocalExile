using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Bestiary;

/// <summary>The Cove's burrow and summon cycle supplements the regular melee, slam, charge and rockstorm kit.</summary>
static class Craiceann
{
    const string Boss = "Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss";
    const string Path = "Metadata/Terrain/Leagues/Bestiary/CreatureBosses/Crab/Objects/CrabPath";
    const int Burrow = 9413, Roar = 7920, Summon = 3468;

    sealed class Cycle
    {
        public uint RoarEffect;
        public double Next;
        public double Emerge;
        public double RoarUntil;
        public double SummonAt;
        public int PathIndex;
        public (int X, int Y) Target;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, Cycle> Cycles = new();

    public static async Task Tick(Player p)
    {
        if (p.Closed || p.LeavingArea || !IsMonsterRunner(p)) return;
        var (id, boss) = p.Area.Monsters.FirstOrDefault(pair => pair.Value.Variety?.Id == Boss);
        if (boss is null) return;
        var cycle = Cycles.GetOrCreateValue(boss);
        double now = AreaTime(p);
        if (cycle.RoarEffect != 0 && (now >= cycle.RoarUntil || boss.Dead || boss.Life == 0))
        {
            uint effect = cycle.RoarEffect;
            cycle.RoarEffect = 0;
            await SendWorldRemoval(p, effect, "0x02bd Craiceann roar ends");
        }
        if (boss.Dead || boss.Life == 0)
        {
            if (cycle.Emerge > 0)
            {
                cycle.Emerge = 0;
                await BurrowState(p, id, boss, 0);
            }
            return;
        }
        // A saved area or a reloaded module may retain the replicated state without the in-flight walk.
        if (cycle.Emerge == 0 && boss.States is { } states && states.IndexOf("generic1") is >= 0 and var index
            && states.SharedStates[index] == 2) await BurrowState(p, id, boss, 0);
        var skills = SkillsFor(p);
        double Cooldown(int effect) => skills.CooldownMs(effect, skills.MaxLevelAt(effect, boss.Level)) / 1000d;
        if (cycle.Emerge > 0)
        {
            if (now < cycle.Emerge) return;
            cycle.Emerge = 0;
            boss.Walk.Teleport(cycle.Target.X, cycle.Target.Y, now);
            await SendWorldRecord(p, id, InstanceProtocol.Teleport(id, cycle.Target.X, cycle.Target.Y,
                worldZ: InstanceProtocol.FollowTerrainZ), $"0x01b7 Craiceann emerges at {cycle.Target}");
            await BurrowState(p, id, boss, 0);
            cycle.RoarUntil = now + skills.CastTimeMs(Roar) / 1000d;
            cycle.SummonAt = cycle.RoarUntil + skills.CastTimeMs(Summon) / 1000d;
            boss.BusyUntil = cycle.SummonAt;
            var roar = ClientTables.TableOrEmpty("MiscAnimated").FirstOrDefault(r => r.Text("Id") == "BestiaryCrabBossRoar");
            if (roar.Table != null && roar.Text("AOFile") is { Length: > 0 } model)
            {
                uint effect = p.Instance.World.NewMonsterId();
                var create = InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(BestiaryEffects.EffectType),
                    BestiaryEffects.EffectBody(cycle.Target, 0, model));
                if (await SendWorldCreate(p, effect, () => create, "0x02bb Craiceann roar", awaitBirth: false))
                    cycle.RoarEffect = effect;
            }
            return;
        }
        if (boss.Asleep || !boss.Aggro)
        {
            cycle.SummonAt = cycle.Next = 0;
            return;
        }
        if (boss.Invulnerable || now < boss.FlinchUntil || MonsterActionFactor(boss, now) <= 0) return;
        if (cycle.SummonAt > 0)
        {
            if (now < cycle.SummonAt) return;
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
            .Select(o => p.Layout.Near((o.X, o.Y)))
            .Select(to => (Cell: to, Distance: double.Hypot(to.X - from.X, to.Y - from.Y)))
            .Where(o => o.Distance >= 12).OrderBy(o => o.Distance).FirstOrDefault();
        if (destination.Distance == 0) return;
        cycle.Target = destination.Cell;
        double duration = Math.Clamp(destination.Distance / Math.Max(1, boss.Walk.Speed), 0.5, 2.5);
        cycle.Emerge = now + duration;
        boss.BusyUntil = cycle.Emerge;
        boss.ActionGeneration++;
        boss.Walk.Order(cycle.Target.X, cycle.Target.Y, now);
        await BurrowState(p, id, boss, 2);
        await SendWorldRecord(p, id, InstanceProtocol.ActionStarted(id, from.X, from.Y, cycle.Target.X, cycle.Target.Y,
            0x2909, p.NextActionSequence(), p.MonsterOrderFlags), $"0x01ab Craiceann {path} from {from} to {cycle.Target}");
    }

    static async Task BurrowState(Player p, uint id, SpawnedMonster boss, int value)
    {
        // NessaCrabSpiritBoss.ot: generic1=2 removes collision and plays sand travel until the state ends.
        if (MonsterStateMachine.TrySet(p, id, boss, "generic1", value, out var packet) && packet != null)
            await SendWorldRecord(p, id, packet, $"0x02bc Craiceann generic1={value}");
    }

    static async Task SummonWave(Player p, uint id, SpawnedMonster boss)
    {
        var skills = SkillsFor(p);
        var stats = skills.EffectStats(Summon, skills.MaxLevelAt(Summon, boss.Level));
        int count = stats.FirstOrDefault(s => s.Item1 == Stat.NumberOfMonstersToSummon).Item2;
        if (count <= 0 || p.Area.Monsters.Any(e => !e.Value.Dead && e.Value.SummonerId == id)) return;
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
        });
    }
}
