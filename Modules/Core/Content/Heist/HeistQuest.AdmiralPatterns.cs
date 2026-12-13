using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        // One roll of GeometryTrigger per cast for the entire party. The
        // trigger gives count, span and annulus, not the server's RNG.
        void Scatter(ClientRow pattern, Cell centre, Func<int, Cell, Task> release)
        {
            int count = pattern.Int("__col3");
            double step = pattern.Int("__col4") / 1000d / count;
            int inner = pattern.Int("__col8"), outer = pattern.Int("__col7");
            var random = new Random(unchecked((int)Id ^ boss.Sequence));
            for (int i = 0; i < count; i++)
            {
                int index = i;
                double radius = Math.Sqrt(inner * inner + random.NextDouble() * (outer * outer - inner * inner));
                var at = Offset(centre, random.NextDouble() * Math.Tau, radius);
                After(index * step, () => release(index, at));
            }
        }

        Func<Func<Cell, bool>, Task> AdmiralHit(SpawnedMonster source, int effect)
        {
            var stats = GolemData.Skill(SkillsFor(p), effect, source.Level).Stats;
            double minion = 1 + stats.GetValueOrDefault(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d;
            var raw = BossKits.AttackFor(p, source.Variety!, source.Level, effect, 0x4000);
            var hit = BossKits.ApplyNativeConversion(raw) with { Effect = effect };
            return async inside =>
            {
                foreach (var member in Party)
                    await ArenaHazards.Hit(member, source.ObjectId, source, hit, inside,
                        () => Current && member.Instance == instance && !boss.Dead && !source.Dead, minion);
            };
        }

        async Task CannonBarrage(Cell target)
        {
            const int trigger = 11603;
            var catalog = SkillsFor(p);
            var pattern = ClientTables.Table("GeometryTrigger").By("Id")[catalog.BehaviourVariation(trigger)].Single();
            int effect = pattern.Int("GrantedEffect");
            var spell = ClientTables.Table("EffectDrivenSkill").By("__col0")[catalog.BehaviourVariation(effect)].Single();
            if (await Summon(8794, target) is not { } daemon) return;
            var skill = daemon.SkillIds.FirstOrDefault(s => s.Effect == effect).Id;
            if (skill == 0) { await Remove(daemon.ObjectId); return; }
            var marker = new StateMachineData([0], 0, ["despawn"]);
            uint warning = await Object("AdmiralDarnawCannoballMarker", target, marker);
            await Animate(warning, 0);
            After(1, () => Animate(warning, 2));
            double span = pattern.Int("__col4") / 1000d;
            After(span, async () =>
            {
                await Change(warning, marker.Set("despawn", 1));
                await Animate(warning, 1);
                After(1, () => Remove(warning));
            });

            // cannonball_once.ao: circular EffectDrivenEvent at 1.2s.
            // Cycle the room's cannons, letting each finish its 2s cast.
            var hit = AdmiralHit(daemon, effect);
            double radius = spell.Int("__col18") * daemon.Effects.AreaScaleFactor;
            Scatter(pattern, target, async (index, at) =>
            {
                if (daemon.Dead) return;
                if (props.Count != 0)
                {
                    uint id = props[index % props.Count].Id;
                    var cannon = new StateMachineData([1, 0], 0, ["cannon_fire_mode", "fire_cannon"]);
                    await Change(id, cannon.Set("fire_cannon", 1));
                    await Animate(id, 0);
                    After(2, async () =>
                    {
                        await Change(id, cannon);
                        await Animate(id, 1);
                    });
                }
                await SendWorldRecord(p, daemon.ObjectId, InstanceProtocol.InstantAction(daemon.ObjectId, skill,
                    at.X, at.Y, sequence: daemon.NextSequence(), triggered: true), "Darnaw cannonball");
                After(1.2, () => hit(pos => Dist(at, pos) <= radius));
            });
            After(span + 1.2, () => Remove(daemon.ObjectId));
        }

        void GeyserField()
        {
            const int damage = 11604;
            var catalog = SkillsFor(p);
            var pattern = ClientTables.Table("GeometryTrigger").By("Id")[catalog.BehaviourVariation(Geysers)].Single();
            var spawn = ClientTables.Table("SpawnObject").By("Id")[catalog.BehaviourVariation(pattern.Int("GrantedEffect"))].Single();
            var type = ClientTables.Table("MiscObjects")[spawn.Ints("MiscObjects").Single()].Text("EffectVirtualPath")!;
            var hit = AdmiralHit(boss, damage);
            double radius = Geometry(catalog, damage).Int("__col6") * boss.Effects.AreaScaleFactor;
            Scatter(pattern, Here, async (_, at) =>
            {
                // SpawnObject 72 currently selects PirateGeyser. Both versions
                // use the same rig, state order and six idle contact frames.
                var state = new StateMachineData([0, 0], 0, ["despawn", "appear"]);
                var body = new QuestObject(at.X, at.Y, ["Positioned", "BaseEvents", "Animated", "StateMachine"], 0)
                    { StateMachine = state };
                uint id = await Visual(type, body.Blob);
                if (id == 0) return;
                await Animate(id, 2);
                After(1, async () =>
                {
                    await Change(id, state.Set("appear", 1));
                    await Animate(id, 1);
                });
                for (int i = 1; i <= 6; i++)
                    After(1 + i * .15, () => hit(pos => Dist(at, pos) <= radius));
                After(2, async () =>
                {
                    await Change(id, state.Set("despawn", 1));
                    await Animate(id, 0);
                });
                After(3, () => Remove(id));
            });
        }
    }
}
