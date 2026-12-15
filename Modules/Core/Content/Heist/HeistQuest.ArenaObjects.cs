using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        readonly List<(uint Id, Cell At)> props = [];

        async Task<uint> Visual(string type, Func<byte[]> body)
        {
            if (!Current || boss.Dead) return 0;
            uint id = instance.World.TakeObjectId();
            if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(type), body()), $"Heist arena {type}", wake: true, awaitBirth: false)) return 0;
            handles.Add(id);
            Save();
            return id;
        }

        async Task Fixtures()
        {
            foreach (var (at, angle) in anchors)
            {
                if (!Current || boss.Dead) return;
                uint id;
                if (row == Darnaw)
                {
                    id = await Object("AdmiralDarnawCannon", at, new([0, 0], 0), angle);
                    await Animate(id, 1);
                }
                else
                {
                    // UnbreakablePylon.ot is a stationary Actor, not a monster
                    // variety. It owns a leveled HeistUnbreakableMk1PylonBeam.
                    var catalog = SkillsFor(p);
                    const int beam = 11565;
                    var skill = catalog.FindByRow(0x4000, beam, catalog.MonsterEffectLevel(beam, boss.Level));
                    if (skill is null) continue;
                    // Its trailing Functions component consumes no creation bytes.
                    var body = new MonsterObject(at.X, at.Y, 1, ["Positioned", "BaseEvents", "Animated", "StateMachine",
                        "Pathfinding", "Stats", "Buffs", "Life", "Actor"], null,
                        StateMachine: new([], 0), Team: 14, Skills: [skill]) { Rotation = angle, Blocking = false };
                    id = await Visual(BossPath + "UnbreakablePylon", body.Blob);
                }
                if (id != 0) props.Add((id, at));
            }
        }

        Task<uint> Object(string name, Cell at, StateMachineData states, float angle = 0)
        {
            string[] parts = name == "VicVoxFireWall" ? ["Positioned", "BaseEvents", "Buffs", "Animated", "StateMachine"]
                : ["Positioned", "BaseEvents", "Animated", "StateMachine"];
            var body = new QuestObject(at.X, at.Y, parts, angle) { StateMachine = states };
            return Visual(BossPath + name, body.Blob);
        }

        Task Change(uint id, StateMachineData states, byte component = 3) => Current && handles.Contains(id)
            ? SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, component, states), "Heist arena state")
            : Task.CompletedTask;

        Task Animate(uint id, uint clip) => Current && handles.Contains(id)
            ? SendWorldRecord(p, id, InstanceProtocol.AnimationUpdate(id, 0, clip), "Heist arena clip")
            : Task.CompletedTask;

        async Task Beam(uint start, Cell a, uint end, Cell b, ushort art, double lifetime)
        {
            var link = new BeamEffectObject(a.X, a.Y, start, b.X * BeamEffectObject.WorldPerCell,
                b.Y * BeamEffectObject.WorldPerCell, end, art);
            uint id = await Visual(BeamEffectObject.TypePath, link.Blob);
            if (id != 0) After(lifetime, () => Remove(id));
        }

        async Task<SpawnedMonster?> Summon(int variety, Cell at, bool autonomous = false)
        {
            if (!Current || boss.Dead || Monsters.Find(variety) is not { Supported: true } type) return null;
            SpawnedMonster? result = null;
            await SpawnMonster(p, type, boss.Level, MonsterRarity.Normal, at.X, at.Y, unrisen: false,
                ownedKit: variety is 8799 or 8800 ? TotemKit(p, type, boss.Level) : null,
                instanceOwned: true, nonBlocking: true, ownedCurrent: () => Current && !boss.Dead, owned: (id, m) =>
                {
                    m.NoRewards = m.ExcludedFromRemaining = m.Aggro = true;
                    if (!autonomous)
                    {
                        m.BusyUntil = double.PositiveInfinity;
                        m.ScriptHeld = m.DamageImmune = true;
                    }
                    handles.Add(id);
                    Save();
                    result = m;
                });
            return result;
        }

        Task Slide(SpawnedMonster body, Cell to, double duration)
        {
            body.Walk.Slide(to.X, to.Y, duration, now);
            return SendWorldRecord(p, body.ObjectId, InstanceProtocol.MoveTo(body.ObjectId,
                to.X, to.Y, (float)duration, 0x7fffffff), "Heist arena movement");
        }

        static double Line(Cell point, Cell a, Cell b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double x = point.X - a.X, y = point.Y - a.Y;
            double u = Math.Clamp((x * dx + y * dy) / Math.Max(1, dx * dx + dy * dy), 0, 1);
            return Math.Sqrt(Math.Pow(x - u * dx, 2) + Math.Pow(y - u * dy, 2));
        }
    }
}
