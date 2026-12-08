using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

static class KosisLightning
{
    const int Left = 11050, Right = 11051, Spawn = 11053, Blast = 11054;
    const string OrbType = "Metadata/Monsters/LeagueAffliction/Demons/FinalBossDeathZones/LightningVolatileObject";
    record Orb(uint Id, (int X, int Y) At);

    public static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8446 && effect is Left or Right;

    public static async Task Fire(Player player, uint id, SpawnedMonster owner, int action, int effect,
        (int X, int Y) aim, double start, ushort sequence)
    {
        if (!await WaitMonsterActionTime(player, id, owner, action, start + .45)) return;
        var catalog = SkillsFor(player);
        var beam = ClientTables.TableOrNull("TriggerBeam")?.Row(effect == Left ? 10 : 11);
        var spawn = ClientTables.TableOrNull("SpawnObject")?.Row(41);
        var placement = GolemData.Skill(catalog, Spawn, owner.Level);
        var trigger = GolemData.Skill(catalog, effect, owner.Level).Stats.GetValueOrDefault(Stat.GenericSkillTriggerSkillsWithId);
        double range = beam?.Int("__col8") ?? 120, width = beam?.Int("__col12") ?? 10;
        var appearance = beam?.Ints("__col2").ToArray() ?? [];
        if (trigger == 0 || trigger != placement.Stats.GetValueOrDefault(Stat.GenericSkillTriggerId)
            || spawn?.Int("Id") != 43 || spawn?.Ints("MiscObjects").Contains(382) != true || appearance.Length == 0
            || QuestObjectTypes.Find(OrbType) is not { } type || !QuestObject.CanSerialize(type.Components, haveStateMachine: true))
            return;
        int state = type.Components.ToList().IndexOf("StateMachine");
        if (state < 0) return;
        var from = owner.Walk.Position(AreaTime(player));
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double side = effect == Left ? -1 : 1;
        double ux = Math.Cos(facing), uy = Math.Sin(facing), distance = Dist(from, aim);
        var orbs = new List<Orb>();
        var visuals = new List<uint>();
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, owner, action);
        var calm = new StateMachineData([0], 0, ["angry"]);
        int count = Math.Clamp(spawn?.Int("__col3") ?? 5, 1, appearance.Length);
        double step = Math.Max(1, spawn?.Int("__col10") ?? 7);
        try
        {
            for (int i = 0; i < count && Current(); i++)
            {
                double along = distance + (i - (count - 1) / 2d) * step;
                if (along < 1 || along > range) continue;
                var at = (X: (int)Math.Round(from.X + ux * along - uy * width * .5 * side),
                    Y: (int)Math.Round(from.Y + uy * along + ux * width * .5 * side));
                if (!player.Layout.WalkableFor(at.X, at.Y, 0)
                    || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(from, at, sight, 1)
                    || ClientPathfinder.Line(from, at).Any(player.Barrier.Contains)) continue;
                uint orbId = player.TakeObjectId();
                var obj = new QuestObject(at.X, at.Y, type.Components) { StateMachine = calm };
                if (!await SendWorldCreate(player, orbId, () => InstanceEntities.CreateObject(
                    orbId, InstanceEntities.ObjectTypeHash(OrbType), obj.Blob()), null,
                    still: Current, wake: true, awaitBirth: false)) continue;
                orbs.Add(new(orbId, at));

                uint beamId = player.TakeObjectId();
                var art = new BeamEffectObject(from.X, from.Y, 0, at.X * BeamEffectObject.WorldPerCell,
                    at.Y * BeamEffectObject.WorldPerCell, 0, (ushort)appearance[i]);
                if (await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(
                    beamId, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), art.Blob()), null,
                    still: Current, wake: true, awaitBirth: false))
                    visuals.Add(beamId);
            }
            if (orbs.Count == 0 || !await WaitMonsterActionTime(player, id, owner, action, start + 1.05)) return;
            var angry = calm.Set("angry", 1);
            foreach (var orb in orbs)
                await SendWorldRecord(player, orb.Id, InstanceEntities.StateMachineUpdate(orb.Id, (byte)state, angry), null, still: Current);
            foreach (uint beamId in visuals) await SendWorldRemoval(player, beamId);
            visuals.Clear();
            if (!await WaitMonsterActionTime(player, id, owner, action, start + 1.55)) return;

            var blast = GolemData.Skill(catalog, Blast, owner.Level);
            var (min, max) = Monsters.BaseDamage(owner.Variety!, owner.Level) ?? (1, 1);
            double radius = ClientTables.TableOrNull("GeometryAttack")?.Row(446)?.Int("__col6") ?? 14;
            var hit = BossKits.AttackFor(player, owner.Variety!, owner.Level, Blast, 0) with
            {
                Effect = Blast, Damage = DamagePacket.Of(DamageType.Lightning, min, max).Scale(blast.Multiplier),
                AreaHitsAllPlayers = true, Spell = true, Use = null
            };
            foreach (var orb in orbs)
                await MonsterAreaHit(player, id, owner, hit, action, orb.At, radius * owner.Effects.AreaScaleFactor, sequence);
            await WaitMonsterActionTime(player, id, owner, action, start + 2.35);
        }
        finally
        {
            var viewer = ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea ? player
                : instance.PlayersExcept(player.Id).FirstOrDefault(peer =>
                    ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea);
            if (viewer is not null)
            {
                foreach (uint beamId in visuals) await SendWorldRemoval(viewer, beamId);
                foreach (var orb in orbs) await SendWorldRemoval(viewer, orb.Id);
            }
        }
    }
}
