using GameServer.Core.Protocol.Instance;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        const int VolatileStorm = 11525, Enrage = 6217, Calm = 6218;

        async Task Engage()
        {
            switch (row)
            {
                case Darnaw:
                    await Stance(1, 1);
                    After(.366, () => State("sword_drawn", 1));
                    Delay(Artillery, 1);
                    Delay(Geysers, 1 + Cooldown(Geysers) / 3);
                    Delay(Wave, 1 + Cooldown(Wave) * 2 / 3);
                    break;
                case Unbreakable:
                    await State("emerge", 1);
                    await Perform(SkillsFor(p).ActionSkillId("Emerge") ?? 0, 3, Here);
                    Delay(Rifle, 3);
                    Delay(MagneticStorm, 3 + Cast(Rifle));
                    break;
                case Nashta:
                    await Stance(1, 1);
                    Delay(VolatileStorm, 1);
                    break;
                case Jamanra:
                    Delay(Enrage, Cooldown(Enrage));
                    break;
                case Vic or Vinny:
                    await Equip(row == Vic);
                    break;
            }
        }

        async Task Rage()
        {
            // ChangeToStance2 is enrage_01 in Jamanra.act. Only the
            // corresponding cleave may be picked until CalmDown.
            bool angry = boss.KitReadyAt.ContainsKey(Calm);
            int effect = angry ? Calm : Enrage;
            if (!Ready(effect)) return;
            await Start(effect, Here);
            // Stance2 is the transition. The enraged attacks and the
            // ChangeToStance1 calm clip are in stance3.
            After(Cast(effect), () => Pose((byte)(angry ? 0 : 2)));
            boss.KitReadyAt.Remove(effect);
            Delay(angry ? Enrage : Calm, Cooldown(effect));
            Allow(angry, 7213, 8194);
            Allow(!angry, 7214);
        }

        void Charged(bool active)
        {
            Allow(!active, 575);
            Allow(active, 576);
        }

        async Task Storm()
        {
            // No health gate is exported for the permanent charge. Use half
            // life. The perma_charge event itself is at 373ms in lightningbolt_02.
            if (!State("perma_charged") && boss.Life * 2L <= boss.MaxLife)
            {
                await Stance(3, 1.133);
                After(.373, async () =>
                {
                    Charged(true);
                    await SetMonsterStateAsync(p, Id, boss, [("charged", 1), ("perma_charged", 1)]);
                });
                return;
            }
            if (!State("perma_charged") && State("charged")
                && now >= boss.KitReadyAt.GetValueOrDefault(VolatileStorm) - Cooldown(VolatileStorm) / 2)
            {
                Charged(false);
                await State("charged", 0);
            }
            if (!Ready(VolatileStorm))
            {
                await DanaiAttack();
                return;
            }
            var target = Target();
            await Start(VolatileStorm, target);
            int action = boss.ActionGeneration;
            // Only the sockets in the current combat pocket are active.
            // The other authored points span the path from the entrance.
            var sockets = anchors.Where(m => Dist(m.At, target) <= 70).OrderBy(m => Dist(m.At, target)).Take(3).ToArray();
            var markers = new List<(uint Id, Cell At)>();
            foreach (var (at, angle) in sockets)
            {
                uint id = await Object("DanaiVolatileMarker", at, new([0, 1], 0), angle);
                if (id != 0) markers.Add((id, at));
            }
            After(3.657, async () =>
            {
                if (boss.ActionGeneration != action) return;
                Charged(true);
                await State("charged", 1);
                await DanaiHit(11526, Here, target, action);
            });
            After(4.070, async () =>
            {
                foreach (var (id, at) in markers)
                {
                    await Remove(id);
                    if (boss.ActionGeneration != action || await Summon(8785, at) is not { } core) continue;
                    await Blast(11524, at, Geometry(SkillsFor(p), 11524).Int("__col6"), source: core);
                    await SendWorldRecord(p, core.ObjectId, InstanceProtocol.ActorAnimation(core.ObjectId, 1, 43),
                        "Nashta volatile emerges");
                    After(1, () => Advance(core, 1));
                }
            });
        }

        async Task Advance(SpawnedMonster core, int stage)
        {
            if (core.Dead) return;
            var at = core.Walk.Position(now);
            int effect = 11504 + stage;
            if (stage > 1) await SetMonsterStateAsync(p, core.ObjectId, core, "stage", stage);
            var target = Party.Where(member => member.Instance == instance && !member.Closed && !member.LeavingArea
                    && member.PlayerLife > 0 && HasPlayerDebuff(member, 1648))
                .Select(member => member.Walk.Position(now)).DefaultIfEmpty(Target()).MinBy(pos => Dist(at, pos));
            double distance = Dist(at, target);
            if (stage < 4 && distance > 8)
            {
                var next = Offset(at, Math.Atan2(target.Y - at.Y, target.X - at.X), Math.Min(distance, core.Walk.Speed * 2));
                await Slide(core, p.Layout.Near(next), 2);
                After(2, () => Advance(core, stage + 1));
                return;
            }
            // The four effects scale radius by 0/50/100/150 percent. The
            // volatile_cast_01 contact lands before its one-second recovery.
            await SendWorldRecord(p, core.ObjectId, InstanceProtocol.ActorAnimation(core.ObjectId, 1, 22),
                "Nashta volatile detonation");
            var catalog = SkillsFor(p);
            var stats = GolemData.Skill(catalog, effect, core.Level).Stats;
            double radius = Geometry(catalog, effect).Int("__col6") * (1 + SkillArea.RadiusPercent(stats.GetValueOrDefault, true) / 100d);
            After(.868, () => Blast(effect, at, radius, .5, core));
            After(1, () => Remove(core.ObjectId));
        }
    }
}
