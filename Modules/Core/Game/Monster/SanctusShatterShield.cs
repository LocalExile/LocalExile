using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

static class SanctusShatterShield
{
    const int Throw = 8891, Shatter = 6987;
    const string Shield = "Metadata/Monsters/LegionLeague/Templar/LegionTemplarShatterShield";
    const string Beam = "Metadata/Effects/Spells/monsters_effects/League_Legion/Templar/boss_shattershield/beam.ao";

    internal static bool Handles(SpawnedMonster boss, int? effect) => boss.Variety?.Row == 7783 && effect == Throw;

    internal static async Task Land(Player player, GameArea area, uint id, SpawnedMonster boss, (int X, int Y) at)
    {
        var spawn = ClientTables.TableOrNull("SpawnObject")?.Row(21);
        if (!ReferenceEquals(player.Area, area) || !MonsterPresent(player, id, boss)
            || spawn?.Int("Id") != 23 || spawn?.Ints("MiscObjects").Contains(297) != true
            || QuestObjectTypes.Find(Shield) is not { } type || !QuestObject.CanSerialize(type.Components)
            || boss.Variety is not { } variety) return;

        var instance = player.Instance;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
            && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
        Player? Viewer() => Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);
        var position = WalkableNear(player, at);
        if (!player.Layout.WalkableFor(position.X, position.Y, 0) || player.Barrier.Contains(position)) return;
        uint shieldId = player.TakeObjectId();
        var body = new QuestObject(position.X, position.Y, type.Components);
        if (!await SendWorldCreate(player, shieldId, () => InstanceEntities.CreateObject(shieldId,
            InstanceEntities.ObjectTypeHash(Shield), body.Blob()), null,
            still: () => Present(player) && MonsterPresent(player, id, boss), wake: true, awaitBirth: false)) return;

        await SendWorldRecord(player, shieldId, InstanceProtocol.AnimationUpdate(shieldId, 0, 2), null);
        SendAfter(player, Math.Max(.5, spawn?.Int("__col3") ?? 4), async () =>
        {
            if (Viewer() is not { } viewer) return;
            if (!MonsterPresent(viewer, id, boss))
            {
                await SendWorldRemoval(viewer, shieldId);
                return;
            }
            await SendWorldRecord(viewer, shieldId, InstanceProtocol.AnimationUpdate(shieldId, 0, 3), null);
            var direction = GroundSlamWave.Direction(position, boss.Walk.Position(AreaTime(viewer)));
            double length = Math.Max(14, ArenaHazards.Distance(position, boss.Walk.Position(AreaTime(viewer))));
            double halfWidth = (ClientTables.TableOrNull("GeometryAttack")?.Row(252)?.Int("__col7") ?? 14)
                * boss.Effects.AreaScaleFactor / 2;
            var payload = BossKits.AttackFor(viewer, variety, boss.Level, Shatter, 0) with
            {
                Effect = Shatter, Spell = true,
            };
            var effects = new List<TimedEffect>();
            await SpawnTimedEffect(viewer, effects, position, Beam, AreaTime(viewer) + .5,
                rotation: (float)Math.Atan2(direction.Y, direction.X));
            SendAfter(viewer, .5, async () =>
            {
                if (Viewer() is not { } remaining) return;
                await ClearAllEffects(remaining, effects);
                await SendWorldRemoval(remaining, shieldId);
            });

            bool Covered((int X, int Y) target)
            {
                double x = target.X - position.X, y = target.Y - position.Y;
                double ahead = x * direction.X + y * direction.Y;
                return ahead >= 0 && ahead <= length && Math.Abs(x * direction.Y - y * direction.X) <= halfWidth;
            }
            foreach (var target in instance.Presence.PlayersExcept(viewer.Id).Prepend(viewer).Where(Present))
                await ArenaHazards.Hit(target, id, boss, payload, Covered, () => MonsterPresent(target, id, boss));
        });
    }
}
