using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

sealed class ValakoMoltenArrows(Player player, uint id, SpawnedMonster owner)
{
    internal const int Parent = 8039, Snipe = 9521, Rain = 1544;
    const int Impact = 9249;
    const string Type = "Metadata/Monsters/LegionLeague/Karui/MoltenRockArrow";
    static readonly StateMachineData Idle = new([0], 0, ["status"]);
    readonly InstanceState instance = player.Instance;
    readonly GameArea area = player.Area;
    readonly List<Rock> rocks = [];

    sealed record Rock(uint Id, (int X, int Y) At, byte StateComponent);

    bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
        && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
    Player? Viewer() => Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);

    internal async Task Deploy((int X, int Y) aim)
    {
        if (QuestObjectTypes.Find(Type) is not { } objectType
            || !QuestObject.CanSerialize(objectType.Components, haveStateMachine: true)) return;
        int component = objectType.Components.ToList().IndexOf("StateMachine");
        if (component is < 0 or > byte.MaxValue) return;
        for (int point = 0; point < 5; point++)
        {
            double angle = point * Math.Tau / 5;
            var at = (X: aim.X + (int)Math.Round(12 * Math.Cos(angle)),
                Y: aim.Y + (int)Math.Round(12 * Math.Sin(angle)));
            if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;

            uint rockId = player.TakeObjectId();
            var body = new QuestObject(at.X, at.Y, objectType.Components) { StateMachine = Idle };
            if (!await SendWorldCreate(player, rockId, () => InstanceEntities.CreateObject(rockId,
                InstanceEntities.ObjectTypeHash(Type), body.Blob()), null,
                still: () => Present(player) && MonsterPresent(player, id, owner), wake: true, awaitBirth: false)) continue;

            var rock = new Rock(rockId, at, (byte)component);
            rocks.Add(rock);
            SendAfter(player, 8, async () =>
            {
                if (rocks.Remove(rock) && Viewer() is { } viewer)
                {
                    await State(viewer, rock, 2);
                    ClearAfter(viewer, rock, .35);
                }
            });
        }
    }

    internal async Task Detonate(int action, (int X, int Y) from, (int X, int Y) aim)
    {
        var trigger = ClientTables.TableOrNull("ExecuteGEAL")?.Row(32);
        var beam = ClientTables.TableOrNull("TriggerBeam")?.Row(2);
        if (trigger?.TextOrNull("Id") != "33" || trigger?.Texts("MetadataIDs").Contains(Type) != true
            || owner.Variety is not { } variety) return;
        int art = beam?.Ints("__col2").FirstOrDefault() ?? 0;
        var direction = GroundSlamWave.Direction(from, aim);
        int range = beam?.Int("__col8") ?? 120;
        var end = (X: from.X + (int)Math.Round(range * direction.X), Y: from.Y + (int)Math.Round(range * direction.Y));
        if (art > 0)
        {
            uint beamId = player.TakeObjectId();
            var link = new BeamEffectObject(from.X, from.Y, 0, end.X * BeamEffectObject.WorldPerCell,
                end.Y * BeamEffectObject.WorldPerCell, 0, (ushort)art);
            if (await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(beamId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), link.Blob()), null,
                still: () => MonsterActionCurrent(player, id, owner, action), wake: true, awaitBirth: false))
            {
                SendAfter(player, .4, () => Viewer() is { } peer ? SendWorldRemoval(peer, beamId) : Task.CompletedTask);
            }
        }

        double delay = (trigger?.Int("__col2") ?? 250) / 1000d;
        double selectionRadius = trigger?.Int("__col5") ?? 30;
        int conversion = GolemData.Skill(SkillsFor(player), Impact, owner.Level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        var hit = BossKits.AttackFor(player, variety, owner.Level, Impact, 0);
        hit = hit with { Effect = Impact, Ranged = true, Damage = hit.Damage.Convert(
            new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, conversion)) };
        double radius = (ClientTables.TableOrNull("GeometryAttack")?.Row(219)?.Int("__col6") ?? 10)
            * owner.Effects.AreaScaleFactor;
        foreach (var rock in rocks.Where(r => ArenaHazards.Distance(r.At, aim) <= selectionRadius).ToArray())
        {
            rocks.Remove(rock);
            await State(player, rock, 1);
            SendAfter(player, delay, async () =>
            {
                if (Viewer() is not { } viewer) return;
                bool Active() => MonsterPresent(viewer, id, owner);
                foreach (var target in instance.Presence.PlayersExcept(viewer.Id).Prepend(viewer).Where(Present))
                    await ArenaHazards.Hit(target, id, owner, hit,
                        at => ArenaHazards.Distance(at, rock.At) <= radius, Active);
                ClearAfter(viewer, rock, .45);
            });
        }
    }

    static Task State(Player viewer, Rock rock, int value) =>
        SendWorldRecord(viewer, rock.Id, InstanceEntities.StateMachineUpdate(rock.Id, rock.StateComponent, Idle.Set("status", value)), null);

    void ClearAfter(Player viewer, Rock rock, double delay) =>
        SendAfter(viewer, delay, () => Viewer() is { } peer ? SendWorldRemoval(peer, rock.Id) : Task.CompletedTask);
}
