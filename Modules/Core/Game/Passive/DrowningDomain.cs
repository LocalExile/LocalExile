using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string DrowningDomainTemplate = "BrineRotAura";
    const ushort BrineRotBuffRow = 2731;

    sealed class RotExposure(SpawnedMonster target)
    {
        public SpawnedMonster Target { get; } = target;
        // Keep tenths until the victim leaves so small DoT ticks accumulate without rounding losses.
        public long LifeLossTenths;
    }

    sealed class DrowningDomain(Player owner, GameArea area, int radius)
    {
        public Player Owner { get; } = owner;
        public GameArea Area { get; } = area;
        public int Radius { get; set; } = radius;
        public Zone Zone { get; set; } = null!;
        public Dictionary<uint, RotExposure> Exposures { get; } = [];
    }

    static readonly RuleTable<Player, DrowningDomain> DrowningDomains = new();
    static readonly RuleTable<GameArea, List<DrowningDomain>> AreaDrowningDomains = new();

    internal static void SetDrowningDomainLocked(Player player, int radius)
    {
        var area = player.Area;
        if (DrowningDomains.TryGetValue(player, out var domain))
        {
            if (radius > 0 && ReferenceEquals(domain.Area, area))
            {
                domain.Radius = radius;
                return;
            }
            DrowningDomains.Remove(player);
            if (ReferenceEquals(domain.Area, area)) ClearDrowningDomainLocked(domain, settle: true);
            else if (domain.Area.Driven && !domain.Area.Owned)
                domain.Area.Defer(_ => ClearDrowningDomainLocked(domain, settle: false));
            else ClearDrowningDomainLocked(domain, settle: false);
        }
        if (radius <= 0) return;
        var applied = new DrowningDomain(player, area, radius);
        applied.Zone = area.Zones.Add(new Zone
        {
            Follows = new EntityId(player.Id),
            Radius = () => applied.Radius,
            Reach = ReachesHostileMonsters(player, body: false),
            Entered = id =>
            {
                if (area.Monsters.GetValueOrDefault(id.Value) is not { WorldHidden: false } monster) return;
                applied.Exposures[id.Value] = new(monster);
                area.Buffs.Set(id.Value, new(BrineRotBuffRow, player.Id));
            },
            Left = id => LeaveDrowningDomainLocked(applied, id.Value, settle: true),
        }, CombatLifetime);
        AreaDrowningDomains.GetOrCreateValue(area).Add(applied);
        DrowningDomains.AddOrUpdate(player, applied);
    }

    internal static void RecordDrowningDomainDotLocked(GameArea area, SpawnedMonster target, int damage)
    {
        if (damage <= 0 || target.Dead || target.Life == 0 || target.Invulnerable || target.EntranceGrace
            || target.Effects[Stat.BaseCannotBeDamaged] > 0 || !AreaDrowningDomains.TryGetValue(area, out var domains)) return;
        foreach (var domain in domains)
            if (domain.Exposures.TryGetValue(target.ObjectId, out var exposure) && ReferenceEquals(exposure.Target, target))
                exposure.LifeLossTenths = Math.Min((long)int.MaxValue * 10, exposure.LifeLossTenths + (long)damage * 3);
    }

    static void LeaveDrowningDomainLocked(DrowningDomain domain, uint id, bool settle)
    {
        if (!domain.Exposures.Remove(id, out var exposure)) return;
        var player = domain.Owner;
        var area = domain.Area;
        area.Buffs.Clear(id, BrineRotBuffRow, player.Id);
        int lifeLoss = (int)(exposure.LifeLossTenths / 10);
        var target = exposure.Target;
        if (!settle || lifeLoss == 0 || !ReferenceEquals(player.Area, area)
            || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), target)
            || target.Dead || target.Life == 0 || target.Invulnerable || target.EntranceGrace
            || target.Effects[Stat.BaseCannotBeDamaged] > 0) return;

        double now = AreaTime(player);
        uint previousLife = target.Life;
        (target.Life, bool stage) = TakeOwnerDamageLocked(player, target, lifeLoss);
        if (target.Kit.Count > 0 && previousLife > target.Life)
            BossKits.TakeDamage(target, (long)previousLife - target.Life, dot: true);
        if (stage) CommitBossStage(player, id, target, now);
        if (target.Life > 0) return;
        target.Dead = true;
        target.Aggro = false;
        target.LastHitBy = player;
        CleanupDeadMonsterLocked(area, id, target);
        CollectVaalSoulAtDeathLocked(player, target);
        player.KillShares.Enqueue(_ => DotKilled(player, id, target));
    }

    static void ClearDrowningDomainLocked(DrowningDomain domain, bool settle)
    {
        domain.Area.Zones.Remove(domain.Zone);
        if (AreaDrowningDomains.TryGetValue(domain.Area, out var domains))
        {
            domains.Remove(domain);
            if (domains.Count == 0) AreaDrowningDomains.Remove(domain.Area);
        }
        foreach (uint id in domain.Exposures.Keys.ToArray()) LeaveDrowningDomainLocked(domain, id, settle);
    }

    internal static IDisposable CleanupDrowningDomains() => new DrowningDomainCleanup();

    sealed class DrowningDomainCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (owner, domain) in DrowningDomains)
            {
                DrowningDomains.Remove(owner);
                if (domain.Area.Driven && !domain.Area.Owned)
                    domain.Area.Defer(_ => ClearDrowningDomainLocked(domain, settle: false));
                else ClearDrowningDomainLocked(domain, settle: false);
            }
        }
    }

    internal static Task LeaveDrowningDomain(Player player)
    {
        InArea(player, _ => SetDrowningDomainLocked(player, 0));
        return Task.CompletedTask;
    }
}
