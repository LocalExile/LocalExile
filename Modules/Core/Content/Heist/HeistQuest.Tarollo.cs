using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const string Pool = "Metadata/Terrain/Leagues/Heist/Objects/Level/FriedrichBloodPool";
    const string SlaveSpawner = "Metadata/Terrain/Leagues/Heist/Objects/Spawners/FriedrichSlaveSpawner";
    const int Friedrich = 8786, Summon = 8196, Detonate = 9714, Explosion = 2216, BoilingBlood = 5715, Quickblood = 8841;
    static readonly string TarolloKey = Boss(Friedrich);

    sealed record Marker(string Key, int X, int Y, float Angle);
    sealed class Tarollo
    {
        public readonly List<Marker> Pools = [], Spawners = [];
        public double Next;
        public bool Done;
    }

    static readonly ConditionalWeakTable<InstanceState, Tarollo> Arenas = new();

    public static void RegisterTarollo(IModuleContext module)
    {
        GameEvents.AreaTick.Add(module.Manifest.Id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash)
            ? (p, _) => TarolloTick(p, module.Lifetime.Stopping) : null);
    }

    static Tarollo Layout(Player p, HeistContractPlan plan)
    {
        var arena = new Tarollo();
        // The six spawner lines are server-only, no_serialise. They are
        // available on the placed room even if absent from RoomObjects.
        foreach (var room in p.Layout.Level!.Records[plan.BossRecord].Rooms)
        foreach (var mark in room.Room.Doodads)
        {
            if (mark.Type is not (Pool or SlaveSpawner)) continue;
            var (x, y, angle) = AreaObjects.Place(room, mark.X, mark.Y, mark.Angle);
            var group = mark.Type == Pool ? arena.Pools : arena.Spawners;
            group.Add(new($"Heist.tarollo.{x}.{y}", x, y, angle));
        }
        return arena;
    }

    static async Task TarolloTick(Player p, CancellationToken stop)
    {
        var instance = p.Instance;
        if (p.Paused || !instance.HasState(TarolloKey) || !IsMonsterRunner(p)
            || HeistTrip.Current(p) is not { BossRecord: > 0 } plan) return;
        bool Current() => !stop.IsCancellationRequested && !p.Closed && !p.LeavingArea && p.Instance == instance;
        if (!Current()) return;
        uint id = ObjectId(instance, TarolloKey);
        if (id == 0) return;
        if (!Arenas.TryGetValue(instance, out var arena))
            arena = Arenas.GetValue(instance, _ => Layout(p, plan));
        double now = AreaTime(p);
        if (arena.Done || now < arena.Next) return;
        arena.Next = now + .1;
        if (!p.Area.Monsters.TryGetValue(id, out var boss) || boss.Dead)
        {
            ExpireHostileGrounds(p, id);
            foreach (var pool in arena.Pools)
            {
                if (!Current()) return;
                uint obj = ObjectId(instance, pool.Key);
                if (obj != 0 && instance.SetState(pool.Key + ".ended")) await Boil(p, obj, 2);
            }
            foreach (var mark in arena.Spawners)
                if (p.Area.Monsters.TryGetValue(ObjectId(instance, mark.Key), out var slave) && !slave.Dead)
                    await RemoveThrall(p, slave);
            arena.Done = Current();
            return;
        }
        if (boss.Asleep || !boss.Aggro) return;
        // Three pool markers, three fight states. No exported health gates:
        // use thirds and never rewind an activated pool after a heal.
        int phase = boss.Life * 3L > boss.MaxLife * 2L ? 1 : boss.Life * 3L > boss.MaxLife ? 2 : 3;
        if (boss.States is { } states && states.TryGet("fight", out int fight))
        {
            phase = Math.Max(phase, fight);
            if (phase > fight)
            {
                await SetMonsterStateAsync(p, id, boss, [("fight", phase), ("point_light", phase == 3 ? 2 : 1)]);
                if (phase > 1 && boss.BusyUntil <= now && SkillsFor(p).ActionSkillId($"ChangeToStance{phase + 1}") is { } skill)
                {
                    var pos = boss.Walk.Position(now);
                    await SendWorldRecord(p, id, InstanceProtocol.ActionStartedNow(id, pos.X, pos.Y, pos.X, pos.Y,
                        skill, boss.NextSequence(), 0x0800, id), $"Heist Tarollo enrage {phase}");
                }
            }
        }
        for (int i = 0; i < arena.Pools.Count && Current(); i++)
        {
            var pool = arena.Pools[i];
            uint obj = ObjectId(instance, pool.Key);
            if (obj == 0)
            {
                obj = instance.World.TakeObjectId();
                var body = new QuestObject(pool.X, pool.Y, ["Positioned", "BaseEvents", "Animated", "StateMachine"],
                    pool.Angle) { StateMachine = new StateMachineData([0], 0, ["boiling"]) };
                if (!await SendWorldCreate(p, obj, () => InstanceEntities.CreateObject(obj,
                    InstanceEntities.ObjectTypeHash(Pool), body.Blob()), "Heist Tarollo pool", wake: true, awaitBirth: false)) continue;
                instance.ContentState[pool.Key] = obj.ToString();
            }
            if (i >= phase || instance.HasState(pool.Key)) continue;
            await Boil(p, obj, 1);
            if (!Current()) return;
            await Blood(p, id, boss.Level, (pool.X, pool.Y), Quickblood);
            instance.SetState(pool.Key);
        }
        if (!Current() || boss.Dead) return;
        var skills = SkillsFor(p);
        double Cooldown(int effect) => skills.CooldownMs(effect, skills.MaxLevelAt(effect, boss.Level)) / 1000d;
        if (!boss.KitReadyAt.TryGetValue(Summon, out double summons))
        {
            boss.KitReadyAt[Summon] = now + skills.CastTimeMs(Summon) / 1000d;
            boss.KitReadyAt[Detonate] = now + Cooldown(Detonate);
        }
        else if (now >= summons)
        {
            boss.KitReadyAt[Summon] = now + Cooldown(Summon);
            for (int i = 0; i < arena.Spawners.Count && Current(); i++)
            {
                var spot = arena.Spawners[i];
                if (p.Area.Monsters.GetValueOrDefault(ObjectId(instance, spot.Key)) is { Dead: false }) continue;
                await Thrall(p, boss.Level, spot, i, () => Current() && !boss.Dead);
            }
        }
        bool detonate = now >= boss.KitReadyAt.GetValueOrDefault(Detonate);
        if (detonate) boss.KitReadyAt[Detonate] = now + Cooldown(Detonate);
        foreach (var mark in arena.Spawners)
        {
            if (!Current() || boss.Dead) return;
            if (!p.Area.Monsters.TryGetValue(ObjectId(instance, mark.Key), out var slave) || slave.Dead) continue;
            if (slave.KitReadyAt.TryGetValue(Explosion, out double end))
            {
                if (now >= end) await Explode(p, boss, slave, now);
            }
            else if (detonate && !slave.Asleep)
            {
                uint actor = slave.ObjectId;
                var at = slave.Walk.Position(now);
                slave.Walk.Teleport(at.X, at.Y, now);
                slave.ActionGeneration++;
                slave.KitReadyAt[Explosion] = slave.BusyUntil = now + skills.CastTimeMs(Explosion) / 1000d;
                await SetMonsterStateAsync(p, actor, slave, "blood_bomb", 1);
                await SendWorldRecord(p, actor, InstanceProtocol.ActionStartedNow(actor, at.X, at.Y, at.X, at.Y,
                    0x4001, slave.NextSequence(), 0x0800, actor), "Heist Tarollo blood bomb");
            }
        }
    }

    static Task Boil(Player p, uint id, int value) => SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, 3,
        new StateMachineData([0], 0, ["boiling"]).Set("boiling", value)), $"Heist Tarollo pool {id} boiling {value}");

    static Task Blood(Player p, uint owner, byte level, (int X, int Y) at, int effect)
    {
        var stats = GolemData.Skill(SkillsFor(p), effect, level).Stats;
        int variation = stats.GetValueOrDefault(Stat.GroundQuicksandArtVariation);
        if (GroundKindOf(effect == Quickblood ? "Quicksand" : "Blood", variation) is not { } kind) return Task.CompletedTask;
        // Variation 5 references HeistFreidrichBloodPoolController. The placed
        // boiling pool already draws its own art above this invisible ground.
        if (effect == Quickblood) kind = kind with { Art = "", BuffRow = BuffRows.Find("heist_freidrich_bloodpool_blood") };
        double lifetime = effect == Quickblood ? double.PositiveInfinity : stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        return PlaceHostileGround(p, owner, kind, new Dictionary<uint, int>
        {
            [Stat.BasePhysicalDamageTakenPerMinute] = stats.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute),
        }, at, kind.ArtCells, lifetime);
    }

    static async Task Thrall(Player p, byte level, Marker spot, int index, Func<bool> current)
    {
        if (Monsters.Find(8787 + index % 2) is not { Supported: true } type) return;
        MonsterKitSkill Skill(int effect, ushort id) => new(effect, BossKits.AttackFor(p, type, level, effect, id)
            with { Effect = effect }, 0);
        var melee = Skill(407, 0x4000);
        // Only the boss may order the suicide cast. Keep it on the Actor,
        // outside the thrall's autonomous melee selection.
        var actor = BossKits.SkillsOf(p, type, level, [melee, Skill(Explosion, 0x4001)]);
        if (actor.Count != 2) return;
        var instance = p.Instance;
        await SpawnMonster(p, type, level, MonsterRarity.Normal, spot.X, spot.Y, rotation: spot.Angle,
            instanceOwned: true, ownedKit: [melee], ownedSkills: actor, unrisen: false, nonBlocking: true,
            ownedCurrent: current, owned: (id, m) =>
            {
                m.Aggro = m.NoRewards = m.ExcludedFromRemaining = true;
                instance.ContentState[spot.Key] = id.ToString();
            });
    }

    static async Task Explode(Player p, SpawnedMonster boss, SpawnedMonster slave, double now)
    {
        var at = slave.Walk.Position(now);
        var hit = BossKits.AttackFor(p, slave.Variety!, slave.Level, Explosion, 0x4001);
        // No radius in the exported suicide spell. Use the footprint of its blood ground.
        double radius = hit.AreaRadius > 0 ? hit.AreaRadius : GroundKindOf("Blood")?.ArtCells ?? 11;
        // Resolve each player's defences, then retire the shared body once.
        var instance = p.Instance;
        var targets = p.Frames.MemberCount > 1 ? p.Frames.Players() : [p];
        foreach (var peer in targets)
            await ArenaHazards.Hit(peer, slave.ObjectId, slave, hit, pos => Dist(pos, at) <= radius,
                () => !slave.Dead && !boss.Dead && peer.Instance == instance);
        if (slave.Dead || p.Instance != instance || p.Closed || p.LeavingArea) return;
        await RemoveThrall(p, slave);
        if (!boss.Dead && p.Instance == instance) await Blood(p, boss.ObjectId, slave.Level, at, BoilingBlood);
    }

    static async Task RemoveThrall(Player p, SpawnedMonster m)
    {
        uint id = m.ObjectId;
        m.Dead = true;
        m.Life = 0;
        m.ActionGeneration++;
        p.Area.Monsters.Remove(id);
        p.Instance.World.MonsterOrigins.TryRemove(id, out _);
        p.Area.MonstersVersion++;
        await SendWorldRemoval(p, id, "Heist Tarollo thrall expired");
    }
}
