using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    sealed partial class Fight
    {
        Task BloodPose(int phase)
        {
            if (boss.Kit is IList<MonsterKitSkill> kit && kit is [{ Effect: TarolloMelee }, ..])
            {
                Strike(p, boss.Variety!, kit, phase == 3);
                boss.Attack = kit[0].Attack;
            }
            return Pose((byte)phase);
        }

        void OnCast(double delay, Func<Task> contact)
        {
            int generation = boss.ActionGeneration;
            After(delay, () => Current && !boss.Dead && boss.ActionGeneration == generation ? contact() : Task.CompletedTask);
        }

        (double Delay, int Radius) SlaveCommand(int effect)
        {
            string id = SkillsFor(p).BehaviourVariation(effect).ToString();
            var row = ClientTables.Table("ExecuteGEAL").First("Id", id);
            return row is { } order ? (order.Int("__col2") / 1000d, order.Int("__col5")) : default;
        }

        async Task BloodPhase(int phase)
        {
            var catalog = SkillsFor(p);
            string name = $"ChangeToStance{phase + 1}";
            var clip = catalog.MonsterContact(boss.Variety!.Id, name, 0);
            double duration = (clip?.LengthMs ?? 0) / 1000d;
            var start = Perform(catalog.ActionSkillId(name) ?? 0, duration + .066, Here);
            if (clip?.FirstEvent("slurp") is { } suck)
            {
                double at = suck.Ms / 1000d;
                OnCast(at, async () =>
                {
                    var skill = boss.SkillIds.FirstOrDefault(s => s.Effect == BloodSuck);
                    if (skill.Id != 0)
                        await SendWorldRecord(p, Id, InstanceProtocol.InstantAction(Id, skill.Id, Here.X, Here.Y,
                            sequence: boss.Sequence, triggered: true), "Heist Tarollo blood extraction");
                });
                // ExecuteGEAL 95 targets these two varieties. The extraction
                // state is local to the script, unlike the shared blood_bomb.
                var command = SlaveCommand(BloodSuck);
                OnCast(at + command.Delay, async () =>
                {
                    foreach (var mark in bloodRoom!.Spawners)
                    {
                        if (!Current || boss.Dead) return;
                        if (ThrallAt(mark) is { } slave && Dist(Here, slave.Walk.Position(now)) <= command.Radius)
                            await RemoveSummon(p, slave);
                    }
                });
            }
            OnCast((clip?.FirstEvent("enrage")?.Ms ?? 0) / 1000d, async () =>
            {
                await SetMonsterStateAsync(p, Id, boss, [("fight", phase), ("point_light", phase == 3 ? 2 : 1)]);
                await Pools(phase);
            });
            OnCast(duration, () => BloodPose(phase));
            await start;
        }

        Task Order(int effect, string contact, Func<Task> apply)
        {
            var clip = SkillsFor(p).MonsterContact(boss.Variety!.Id, SkillCatalog.EffectAnimationName(effect)!, 0);
            // An already-created, pre-upgrade Actor lacks both command slots.
            // Keep its cooldown and timing without inventing a wire skill ID.
            var start = Start(effect, Here);
            if (!boss.SkillIds.Any(s => s.Effect == effect))
            {
                boss.BusyUntil = now + Cast(effect);
                boss.ActionGeneration++;
            }
            if (clip?.FirstEvent(contact) is { } e)
                OnCast(Cast(effect) * e.Fraction(clip.LengthMs) + (effect == Detonate ? SlaveCommand(effect).Delay : 0), apply);
            return start;
        }

        SpawnedMonster? CorpseAt(Marker mark) =>
            SlaveAt(mark) is { Dead: true, CorpseConsumed: false } m
                && !m.Ailments.Shattered ? m : null;

        async Task DetonateSlaves()
        {
            int radius = SlaveCommand(Detonate).Radius;
            SpawnedMonster? corpse = null;
            foreach (var mark in bloodRoom!.Spawners)
            {
                if (!Current || boss.Dead) return;
                if (ThrallAt(mark) is not { Asleep: false } slave)
                {
                    if (CorpseAt(mark) is { } body && Dist(Here, body.Walk.Position(now)) <= radius) corpse ??= body;
                    continue;
                }
                var at = slave.Walk.Position(now);
                if (Dist(Here, at) > radius || slave.KitReadyAt.ContainsKey(Explosion)) continue;
                ushort skill = slave.SkillIds.FirstOrDefault(s => s.Effect == Explosion).Id;
                if (skill == 0) continue;
                var clip = SkillsFor(p).MonsterContact(slave.Variety!.Id, SkillCatalog.EffectAnimationName(Explosion)!, 0);
                uint actor = slave.ObjectId;
                slave.Walk.Teleport(at.X, at.Y, now);
                slave.ActionGeneration++;
                slave.BusyUntil = now + Cast(Explosion);
                slave.KitReadyAt[Explosion] = now + Cast(Explosion) * (clip?.ContactFraction ?? 1);
                await SetMonsterStateAsync(p, actor, slave, "blood_bomb", 1);
                if (!Current || slave.Dead || boss.Dead) return;
                await SendWorldRecord(p, actor, InstanceProtocol.ActionStartedNow(actor, at.X, at.Y, at.X, at.Y,
                    skill, slave.NextSequence(), 0x0800, actor), "Heist Tarollo blood bomb");
            }
            if (corpse is null || boss.Kit.FirstOrDefault(k => k.Effect == CorpseBlast) is not { } blast) return;
            var where = corpse.Walk.Position(now);
            var data = GolemData.Skill(SkillsFor(p), CorpseBlast, boss.Level).Stats;
            OnCast(data.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) / 1000d, async () =>
            {
                if (!corpse.Dead || corpse.CorpseConsumed || corpse.Ailments.Shattered
                    || p.Area.Monsters.GetValueOrDefault(corpse.ObjectId) != corpse) return;
                corpse.CorpseConsumed = true;
                await RemoveSummon(p, corpse);
                if (Current && !boss.Dead) await Blast(CorpseBlast, where, GroundKindOf("Blood")?.ArtCells ?? 11);
            });
            await SendWorldRecord(p, Id, InstanceProtocol.InstantAction(Id, blast.Attack.SkillId, where.X, where.Y,
                targetObjectId: corpse.ObjectId, sequence: boss.Sequence, triggered: true), "Heist Tarollo detonate dead");
        }
    }
}
