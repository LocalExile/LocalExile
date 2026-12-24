using GameServer.Core.World;
using GameServer.Core.Projectiles;

public static partial class Game
{
    const int LegacyMonsterFuseArrow = 1113;
    const int ModernMonsterFuseArrow = 1117;

    internal static bool IsMonsterFuseArrow(MonsterCatalog.Variety? variety, int? effect) =>
        (variety?.Row, effect) is (8, LegacyMonsterFuseArrow) or (8903, ModernMonsterFuseArrow);

    sealed class MonsterFuseGroup(HostileProjectileOffense first, ushort row)
    {
        internal readonly HostileProjectileOffense First = first;
        internal readonly ushort Row = row;
        internal DamagePacket Damage = DamagePacket.Empty;
        internal int Count;
        internal long Due;
    }

    static readonly RuleTable<ProjectileSession, Dictionary<(uint Owner, int Effect), MonsterFuseGroup>> MonsterFuses = new();

    static void AttachMonsterFuseArrow(ProjectileSession session, HostileProjectileOffense shot, ProjectileDamage contact)
    {
        if (contact.IsArea || !IsMonsterFuseArrow(shot.Monster.Variety, shot.Attack.Effect)) return;
        var player = session.Player;
        int effect = shot.Attack.Effect!.Value;
        var native = GolemData.Skill(SkillsFor(player), effect, shot.Monster.Level).Stats;
        int Get(uint stat) => native.GetValueOrDefault(stat);
        bool legacy = effect == LegacyMonsterFuseArrow;
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), _ => 0, Get);
        if (duration <= 0) return;
        var groups = MonsterFuses.GetValue(session, _ => []);
        var key = (shot.MonsterId, effect);
        if (!groups.TryGetValue(key, out var group))
        {
            group = new(shot, legacy ? (ushort)68 : (ushort)1432);
            groups.Add(key, group);
        }

        group.Count++;
        var fire = legacy
            ? new DamageRange(Get(Stat.MinimumFireDamagePerFuseArrowOrb), Get(Stat.MaximumFireDamagePerFuseArrowOrb))
            : new DamageRange(Get(Stat.ExplosiveArrowExplosionMinimumAddedFireDamage), Get(Stat.ExplosiveArrowExplosionMaximumAddedFireDamage));
        // The mods' own hit: MonsterTemporaryHit adds the temporary stats when it lands.
        var extra = shot.Monster.Mods.Effects.Hit(DamagePacket.Empty.Add(DamageType.Fire, fire), shot.Monster.Level);
        if (!legacy)
            extra = extra.Add(shot.Attack.Damage.Scale(Math.Max(0, 1 + Get(Stat.ExplosiveArrowExplosionBaseDamagePlusPermyriad) / 10000d)));
        group.Damage = group.Damage.Add(extra);

        int limit = legacy ? Get(Stat.MaxFuseArrowOrbs) : Get(Stat.ExplosiveArrowStackLimit);
        if (player.PlayerLife == 0 || limit > 0 && group.Count >= limit)
        {
            DetonateMonsterFuse(session, groups, key, group, contact.At);
            return;
        }

        if (group.Count == 1 || legacy)
        {
            long due = group.Due = contact.At + ProjectileRuntime.Time(duration);
            session.ScheduleContact(due, () => group.Due == due,
                () => DetonateMonsterFuse(session, groups, key, group, due));
        }
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(group.Row, shot.MonsterId,
            new Dictionary<uint, int> { [Stat.CurrentFuseArrowOrbs] = group.Count }));
    }

    static void DetonateMonsterFuse(ProjectileSession session, Dictionary<(uint Owner, int Effect), MonsterFuseGroup> groups,
        (uint Owner, int Effect) key, MonsterFuseGroup group, long at)
    {
        if (!groups.TryGetValue(key, out var current) || !ReferenceEquals(current, group)) return;
        groups.Remove(key);
        var player = session.Player;
        player.Area.Buffs.Clear(player.Id, group.Row, key.Owner);
        var first = group.First;
        var native = GolemData.Skill(SkillsFor(player), key.Effect, first.Monster.Level).Stats;
        int Get(uint stat) => native.GetValueOrDefault(stat);
        int extra = group.Count * Get(Stat.FuseArrowExplosionRadiusPlusPerFuseArrowOrb);
        if (Get(Stat.ExplosiveArrowMaximumBonusExplosionRadius) is > 0 and var cap) extra = Math.Min(extra, cap);
        double radius = SkillArea.Radius(15 + extra, Get, spell: false) * first.Monster.Effects.AreaScaleFactor;
        var attack = first.Attack with
        {
            Damage = group.Damage.Scale(Math.Max(0, 1 + group.Count * Get(Stat.ExplosiveArrowHitDamagePlusPctFinalPerStack) / 100d)),
            Projectile = null, Secondary = true,
        };
        double now = Math.Max(AreaTime(player), at / (double)ProjectileRuntime.QuantaPerSecond);
        var centre = player.Walk.Position(now);
        session.RainArt(ProjectileSession.Vector(centre), ExplosiveArrowExplosion, 1, radius);
        var area = player.Area;
        session.Enqueue(async () =>
        {
            bool Current() => ReferenceEquals(player.Area, area);
            foreach (var peer in player.Instance.Presence.PlayersExcept(player.Id).Prepend(player))
                if (ReferenceEquals(peer.Area, area) && peer.PlayerLife > 0)
                    await MonsterDetachedAreaHit(peer, key.Owner, first.Monster, attack, centre, radius, first.Sequence, Current);
        });
    }

    static void DetonateMonsterFusesOnPlayerDeath(Player player)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (player.ProjectileRuntime is not ProjectileSession { Active: true } session
            || !MonsterFuses.TryGetValue(session, out var groups)) return;
        foreach (var (key, group) in groups.ToArray())
            DetonateMonsterFuse(session, groups, key, group, session.Runtime.Now);
    }
}
