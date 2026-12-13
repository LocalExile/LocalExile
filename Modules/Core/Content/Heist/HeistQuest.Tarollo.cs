using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const string Pool = "Metadata/Terrain/Leagues/Heist/Objects/Level/FriedrichBloodPool";
    const string SlaveSpawner = "Metadata/Terrain/Leagues/Heist/Objects/Spawners/FriedrichSlaveSpawner";
    const int Friedrich = 8786, TarolloSummon = 8196, Detonate = 9714, Explosion = 2216, BoilingBlood = 5715, Quickblood = 8841;
    const int SlaveEmerge = 8796;

    sealed record Marker(string Key, int X, int Y, float Angle);
    sealed class BloodRoom
    {
        public readonly List<Marker> Pools = [], Spawners = [];
        public BloodRoom(IReadOnlyList<PlacedRoom> rooms)
        {
            // The six server-only spawners live on the ARM rather than RoomObjects.
            foreach (var room in rooms)
            foreach (var mark in room.Room.Doodads)
            {
                if (mark.Type is not (Pool or SlaveSpawner)) continue;
                var (x, y, angle) = AreaObjects.Place(room, mark.X, mark.Y, mark.Angle);
                var group = mark.Type == Pool ? Pools : Spawners;
                group.Add(new($"Heist.tarollo.{x}.{y}", x, y, angle));
            }
        }
    }

    sealed partial class Fight
    {
        readonly BloodRoom? bloodRoom;

        async Task Tarollo(uint actor)
        {
            if (bloodRoom is null) return;
            // Pool and spawner keys predate the other arena controllers. They
            // persist in the instance, including when the area runner changes.
            if (!p.Area.Monsters.TryGetValue(actor, out var m) || m.Dead || instance.HasState(key + ".defeated"))
            {
                if (m is null && !instance.HasState(key + ".defeated") && p.Area.DormantMonsters.ContainsKey(actor)) return;
                pending.Clear();
                ExpireHostileGrounds(p, actor);
                foreach (var pool in bloodRoom.Pools)
                {
                    if (!Current) return;
                    uint obj = ObjectId(instance, pool.Key);
                    if (obj != 0 && instance.SetState(pool.Key + ".ended")) await Boil(p, obj, 2);
                }
                foreach (var mark in bloodRoom.Spawners)
                {
                    if (!Current) return;
                    if (ThrallAt(mark) is { } slave) await RemoveSummon(p, slave);
                    instance.ContentState.TryRemove(mark.Key, out _);
                }
                ended = Current;
                return;
            }
            boss = m;
            while (Current && !boss.Dead && pending.TryPeek(out _, out var due) && due <= now)
                await pending.Dequeue()();
            if (!Current || boss.Dead) return;
            foreach (var mark in bloodRoom.Spawners)
            {
                if (ThrallAt(mark) is not { } slave || !slave.KitReadyAt.TryGetValue(Explosion, out double end) || now < end) continue;
                // Claim the blast before the first await. A departing last
                // viewer may leave only the removal for the next runner.
                if (double.IsNegativeInfinity(end)) await RemoveSummon(p, slave);
                else
                {
                    slave.KitReadyAt[Explosion] = double.NegativeInfinity;
                    await Explode(p, boss, slave, now);
                }
                if (!Current || boss.Dead) return;
            }
            if (boss.Asleep || !boss.Aggro || MonsterActionFactor(boss, now) <= 0 || boss.FlinchUntil > now) return;
            // Old instances can carry the generic boss kit. Keep those exact
            // wire slots but prevent the planner casting child effects singly.
            if (!restored)
            {
                restored = true;
                if (boss.Kit is IList<MonsterKitSkill> skills)
                    for (int i = 0; i < skills.Count; i++)
                        if (skills[i] is { ContinuationOnly: false, Effect: not TarolloMelee } skill)
                            skills[i] = skill with { ContinuationOnly = true };
            }
            // Give the encounter clock a decision at the end of each recovery.
            // Otherwise consecutive adjacent AI swings can starve an enrage.
            if (boss.Kit is IList<MonsterKitSkill> melee && melee is [{ Effect: TarolloMelee } first, ..]
                && first.ContinuationOnly != (boss.BusyUntil > now))
                melee[0] = first with { ContinuationOnly = !first.ContinuationOnly };
            if (boss.BusyUntil > now) return;
            int phase = boss.States?.TryGet("fight", out int fight) == true ? fight : 0;
            // A reload or flinch between the enrage event and clip end leaves
            // the shared state ahead of the pose. Resume without replaying it.
            if (phase > 0 && instance.World.MonsterOrigins.TryGetValue(Id, out var origin)
                && origin.Object.ActorStance != phase)
            {
                await BloodPose(phase);
                return;
            }
            // [ESTIMATE] No exported health gates. The ACT uses one activation
            // and two distinct enrage events, even when one hit crosses both.
            int targetPhase = boss.Life * 3L > boss.MaxLife * 2L ? 1 : boss.Life * 3L > boss.MaxLife ? 2 : 3;
            if (phase < targetPhase)
            {
                await BloodPhase(phase + 1);
                return;
            }
            await Pools(phase);
            if (!Current || boss.Dead) return;
            var spawners = bloodRoom.Spawners;
            if (!boss.KitReadyAt.ContainsKey(Detonate)) Delay(Detonate, Cooldown(Detonate));
            if (Ready(Detonate) && spawners.Any(m => ThrallAt(m) is { Asleep: false } || CorpseAt(m) != null))
                await Order(Detonate, "contact", DetonateSlaves);
            else if (Ready(TarolloSummon) && spawners.Any(m => ThrallAt(m) is null))
                await Order(TarolloSummon, "summon", SummonSlaves);
            else
                await BloodAttacks(phase);
        }

        SpawnedMonster? SlaveAt(Marker mark)
        {
            uint actor = ObjectId(instance, mark.Key);
            var m = p.Area.Monsters.GetValueOrDefault(actor) ?? p.Area.DormantMonsters.GetValueOrDefault(actor);
            if (m?.Variety?.Row is not (8787 or 8788)) return null;
            uint owner = ObjectId(instance, key);
            // Before the full Actor kit these six summons tracked ownership
            // only via the marker. Adopt that body's existing ID on reload.
            if (m.NoRewards && m.ExcludedFromRemaining) m.SummonerId ??= owner;
            return m.SummonerId == owner ? m : null;
        }

        SpawnedMonster? ThrallAt(Marker mark) => SlaveAt(mark) is { Dead: false } m ? m : null;

        async Task Pools(int phase)
        {
            for (int i = 0; i < bloodRoom!.Pools.Count && Current && !boss.Dead; i++)
            {
                var pool = bloodRoom.Pools[i];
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
                if (!Current || boss.Dead) return;
                await Blood(p, Id, boss.Level, (pool.X, pool.Y), Quickblood);
                instance.SetState(pool.Key);
            }
        }

        async Task SummonSlaves()
        {
            for (int i = 0; i < bloodRoom!.Spawners.Count && Current && !boss.Dead; i++)
            {
                var spot = bloodRoom.Spawners[i];
                if (ThrallAt(spot) != null || Monsters.Find(8787 + i % 2) is not { Supported: true } type) continue;
                var skills = SkillsFor(p);
                var kit = ScriptedKit(p, type, boss.Level, 407);
                uint id = await SpawnMonster(p, type, boss.Level, MonsterRarity.Normal, spot.X, spot.Y, rotation: spot.Angle,
                    instanceOwned: true, ownedKit: kit, unrisen: false, nonBlocking: true,
                    ownedCurrent: () => Current && !boss.Dead, owned: (id, m) =>
                    {
                        m.SummonerId = Id;
                        m.Aggro = m.NoRewards = m.ExcludedFromRemaining = true;
                        instance.ContentState[spot.Key] = id.ToString();
                    });
                if (id == 0 || !Current || boss.Dead || ThrallAt(spot) is not { } slave) continue;
                // WalkEmerge has no standalone animation. Follow the native
                // distance in world units from the spawner toward the arena.
                var from = slave.Walk.Position(now);
                double distance = GolemData.Skill(skills, SlaveEmerge, boss.Level).Stats.GetValueOrDefault(Stat.WalkEmergeDistance)
                    / WorldUnits.PerCell;
                var to = Offset(from, Math.Atan2(Here.Y - from.Y, Here.X - from.X), Math.Min(Dist(from, Here), distance));
                if (to != from && p.Layout.WalkableFor(to.X, to.Y, 1) && !p.Barrier.Contains(to))
                {
                    slave.BusyUntil = now + Cast(SlaveEmerge);
                    await Slide(slave, to, Cast(SlaveEmerge));
                }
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

    static async Task Explode(Player p, SpawnedMonster boss, SpawnedMonster slave, double now)
    {
        var at = slave.Walk.Position(now);
        ushort slot = slave.SkillIds.FirstOrDefault(s => s.Effect == Explosion).Id;
        var hit = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, slave.Variety!, slave.Level, Explosion, slot)) with { Effect = Explosion };
        // No radius in the exported suicide spell. Use the footprint of its blood ground.
        double radius = hit.AreaRadius > 0 ? hit.AreaRadius : GroundKindOf("Blood")?.ArtCells ?? 11;
        // Resolve each player's defences, then retire the shared body once.
        var instance = p.Instance;
        var targets = p.Frames.MemberCount > 1 ? p.Frames.Players() : [p];
        foreach (var peer in targets)
            await ArenaHazards.Hit(peer, slave.ObjectId, slave, hit, pos => Dist(pos, at) <= radius,
                () => !slave.Dead && !boss.Dead && peer.Instance == instance);
        var runner = targets.FirstOrDefault(peer => peer.Instance == instance && !peer.Closed && !peer.LeavingArea);
        if (slave.Dead || runner == null) return;
        await RemoveSummon(runner, slave);
        if (!boss.Dead && runner.Instance == instance) await Blood(runner, boss.ObjectId, slave.Level, at, BoilingBlood);
    }

    static async Task RemoveSummon(Player p, SpawnedMonster m)
    {
        uint id = m.ObjectId;
        m.Dead = true;
        m.Life = 0;
        m.ActionGeneration++;
        p.Area.Monsters.Remove(id);
        p.Area.DormantMonsters.Remove(id);
        p.Instance.World.MonsterOrigins.TryRemove(id, out _);
        p.Area.MonstersVersion++;
        await SendWorldRemoval(p, id, "Heist boss summon expired");
    }
}
