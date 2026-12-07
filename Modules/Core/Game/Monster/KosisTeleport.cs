using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

static class KosisTeleport
{
    public const int Cast = 11019;
    const int CorruptedBlood = 11020, Chaos = 11021;

    public static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8446 && effect is Cast or CorruptedBlood or Chaos;

    public static async Task Land(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) from, (int X, int Y) destination, (int X, int Y) aim, double startedAt, double seconds, ushort sequence)
    {
        var clip = SkillsFor(player).MonsterContact(boss.Variety!.Id, "Teleport", sequence);
        var geometryEvent = clip?.FirstEvent("geo_attack2");
        // The two native attack clips each emit their own geometry event.
        bool secondVariant = clip is null ? AnimationVariantSelector.Select(sequence, [1u, 1u]) == 1
            : geometryEvent is not null || clip.Animation == "attack_02";
        geometryEvent ??= clip?.FirstEvent("geo_attack");
        double Fraction(int? ms, double fallback) => ms is int time && clip is { LengthMs: > 0 }
            ? Math.Clamp((double)time / clip.LengthMs, 0, 1) : fallback;
        double arrival = Fraction(clip?.FirstEvent("emerge")?.Ms, secondVariant ? .253 : .324);
        double contact = Fraction(geometryEvent?.Ms, secondVariant ? .808 : .777);
        if (!await WaitMonsterActionTime(player, id, boss, action, startedAt + seconds * arrival)) return;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            int size = Math.Max(0, LivingCollision.Size(boss));
            if (!player.Layout.WalkableFor(destination.X, destination.Y, size) || player.Barrier.Contains(destination))
                return null;
            boss.Walk.Teleport(destination.X, destination.Y, AreaTime(player));
            return InstanceProtocol.Teleport(id, destination.X, destination.Y);
        })) return;
        if (!await WaitMonsterActionTime(player, id, boss, action, startedAt + seconds * Math.Max(arrival, contact))) return;
        if (boss.Kit.FirstOrDefault(skill => skill.Effect == (secondVariant ? Chaos : CorruptedBlood)) is not { } payload)
            return;
        var pattern = ClientTables.TableOrNull("GeometryAttack")?.Row(secondVariant ? 409 : 408);
        double radius = pattern?.Int("__col6") is > 0 and var cells ? cells : 22;
        double width = pattern?.Int("__col3") is > 0 and var degrees ? degrees : secondVariant ? 215 : 153;
        double dx = aim.X - destination.X, dy = aim.Y - destination.Y;
        if (dx == 0 && dy == 0) (dx, dy) = (destination.X - from.X, destination.Y - from.Y);
        double length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        var cone = new MonsterAreaCone(dx / length, dy / length, Math.Cos(width * Math.PI / 360), Knockback: true);
        await MonsterAreaHit(player, id, boss, payload.Attack with { AreaCone = cone }, action,
            destination, radius * boss.Effects.AreaScaleFactor, sequence);
    }
}
