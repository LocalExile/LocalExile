using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class HarvestSquidBarrage
{
    const int Cast = 8161, Beam = 9527, Impact = 7112;
    const double CastSeconds = 3.23;
    static readonly double[] Contacts = [.962337, 1.072450, 1.198670, 1.284310];

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8590 && effect is Cast or Beam or Impact;

    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8590 && effect == Cast;

    internal static MonsterKitSkill? Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        if (effect == Beam) return null;
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with { Effect = effect, Use = null };
        if (effect == Cast)
            return new(effect, attack with
            {
                Seconds = CastSeconds, Range = 75, Ranged = true,
                Damage = DamagePacket.Empty, Projectile = null,
            }, 7);

        var native = GolemData.Skill(SkillsFor(player), effect, level);
        var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
        return new MonsterKitSkill(effect, attack with
        {
            Spell = true, Ranged = true, AreaHitsAllPlayers = true,
            Damage = DamagePacket.Of(DamageType.Lightning, min, max).Scale(native.Multiplier),
        }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var table = ClientTables.TableOrNull("TriggerBeam")?.Row(12);
        var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(492);
        var hit = monster.Kit.FirstOrDefault(skill => skill.Effect == Impact)?.Attack;
        if (hit is null || table is not { } beam || geometry is not { } impact) return;
        var catalog = SkillsFor(player);
        int trigger = GolemData.Skill(catalog, Beam, monster.Level).Stats.GetValueOrDefault(Stat.GenericSkillTriggerSkillsWithId);
        if (trigger == 0 || trigger != GolemData.Skill(catalog, Impact, monster.Level).Stats
            .GetValueOrDefault(Stat.GenericSkillTriggerId)) return;
        var assets = beam.Ints("__col2").ToArray();
        var positions = beam.Ints("__col3").ToArray();
        if (assets.Length != Contacts.Length || positions.Length != Contacts.Length) return;

        var direction = GroundSlamWave.Direction(origin, aim);
        (int X, int Y) Point(double along, double side) => (
            origin.X + (int)Math.Round(direction.X * along - direction.Y * side),
            origin.Y + (int)Math.Round(direction.Y * along + direction.X * side));
        double reach = Math.Clamp(ArenaHazards.Distance(origin, aim), 15, beam.Int("__col8"));
        double gap = beam.Int("__col12");
        double radius = impact.Int("__col6") * monster.Effects.AreaScaleFactor;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);

        for (int index = 0; index < positions.Length; ++index)
        {
            double at = start + seconds * Contacts[index] / CastSeconds;
            if (!await WaitMonsterActionTime(player, id, monster, action, at)) return;
            double side = (positions[index] - (positions[0] + positions[^1]) / 2d) * gap;
            var from = Point(12, side * .2);
            var end = Point(reach, side);
            if (player.Barrier.Contains(end)) continue;
            uint visual = player.TakeObjectId();
            var art = new BeamEffectObject(from.X, from.Y, 0, end.X * BeamEffectObject.WorldPerCell,
                end.Y * BeamEffectObject.WorldPerCell, 0, (ushort)assets[index]);
            if (!await SendWorldCreate(player, visual, () => InstanceEntities.CreateObject(visual,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), art.Blob()), null,
                still: Current, wake: true, awaitBirth: false)) return;
            SendAfter(player, .5, () =>
            {
                var viewer = instance.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(peer =>
                    ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea);
                return viewer is null ? Task.CompletedTask : SendWorldRemoval(viewer, visual);
            });
            if (!await SendMonsterAction(player, id, monster, action, () => InstanceProtocol.InstantAction(id, hit.SkillId,
                from.X, from.Y, end, targetObjectId: 0, sequence: sequence, triggered: true))) return;
            await MonsterAreaHit(player, id, monster, hit, action, end, radius, sequence);
        }
    }
}
