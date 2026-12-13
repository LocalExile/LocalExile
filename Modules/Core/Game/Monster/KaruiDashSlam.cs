using GameServer.Core;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

static class KaruiDashSlam
{
    const int Cast = 10517, Trail = 9266, Finale = 9267, Cone = 9130;
    const double NativeSeconds = 2.5, LeaveGround = .906433, HitGround = 1.44152;
    static readonly double[] Contacts = [.98375, 1.12617, 1.27336, 1.35981, 1.50439];

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7696 && effect == Cast;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, ushort skill) =>
        BossKits.AttackFor(player, variety, level, Cast, skill) with
        {
            Effect = Cast, Seconds = NativeSeconds, Range = 65, Ranged = true,
            Damage = DamagePacket.Empty, Use = null,
        };

    internal static (int X, int Y) Landing(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) aim)
    {
        var stats = GolemData.Skill(SkillsFor(player), Cast, m.Level).Stats;
        double distance = Math.Max(0, ArenaHazards.Distance(from, aim)
            + stats.GetValueOrDefault(Stat.Of("walk_emerge_extra_distance")));
        return ArenaHazards.Landing(player, m, from, ArenaHazards.Toward(from, aim, Math.Min(65, distance)));
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster actor, int action, (int X, int Y) from,
        (int X, int Y) end, double start, double seconds)
    {
        if (actor.Variety is not { } kind) return;
        var instance = player.Instance;
        var area = player.Area;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
            && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
        bool Current() => MonsterActionCurrent(player, id, actor, action) && Present(player);
        double At(double beat) => start + seconds * beat / NativeSeconds;
        if (!await WaitMonsterActionTime(player, id, actor, action, At(LeaveGround))) return;
        using (ProjectileMutation(player))
            if (Current()) actor.Walk.Slide(end.X, end.Y, At(HitGround) - At(LeaveGround), AreaTime(player));

        var direction = GroundSlamWave.Direction(from, end);
        double scale = actor.Effects.AreaScaleFactor;
        var tables = ClientTables.TableOrNull("GeometryAttack");
        var animation = ClientTables.TableOrNull("MiscAnimated");
        var catalog = SkillsFor(player);
        var effects = new List<TimedEffect>();
        try
        {
            for (int i = 0; i < Contacts.Length; i++)
            {
                double beat = Contacts[i];
                if (!await WaitMonsterActionTime(player, id, actor, action, At(beat))) return;
                int effect = i < 3 ? Trail : i == 3 ? Finale : Cone;
                int shape = i < 3 ? 246 : i == 3 ? 257 : 234;
                if (tables?.Row(shape) is not { } geometry) continue;
                var at = i < 3 ? actor.Walk.Position(At(beat)) : end;
                int conversion = GolemData.Skill(catalog, effect, actor.Level).Stats
                    .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
                var payload = BossKits.AttackFor(player, kind, actor.Level, effect, 0);
                payload = payload with
                {
                    Effect = effect,
                    Damage = payload.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, conversion)),
                };
                double length = geometry.Int("__col6") * scale;
                double halfWidth = geometry.Int("__col7") * scale / 2;
                double edge = Math.Cos(geometry.Int("__col23") * Math.PI / 360);
                bool Covered((int X, int Y) point)
                {
                    double dx = point.X - at.X, dy = point.Y - at.Y;
                    double ahead = dx * direction.X + dy * direction.Y;
                    if (effect == Cone)
                    {
                        double range = Math.Sqrt(dx * dx + dy * dy);
                        return range <= length && ahead >= range * edge;
                    }
                    return Math.Abs(ahead) <= length / 2 && Math.Abs(direction.X * dy - direction.Y * dx) <= halfWidth;
                }
                int row = geometry.Ints("Animation").FirstOrDefault();
                if (animation?.Row(row)?.TextOrNull("AOFile") is { } art)
                    await SpawnTimedEffect(player, effects, at, art, At(NativeSeconds),
                        (float)scale, (float)Math.Atan2(direction.Y, direction.X));
                foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present))
                    await ArenaHazards.Hit(peer, id, actor, payload, Covered, Current);
            }
            await WaitMonsterActionTime(player, id, actor, action, At(NativeSeconds));
        }
        finally
        {
            var viewer = Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);
            if (viewer is not null) await ClearAllEffects(viewer, effects);
        }
    }
}
