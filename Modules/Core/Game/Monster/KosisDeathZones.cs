using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

public static class KosisDeathZones
{
    const string ZoneVariety = "Metadata/Monsters/InvisibleFire/AfflictionBossFinalDeathZone";
    public const int GrowBeam = 11012, Summon = 11052, Detonate = 9691;
    const int ExplosionEffect = 11036;
    const ushort ExplosionSkill = 0x4000, InnerBuff = 1490, OuterBuff = 1491;
    const double InitialRadius = 8, MaximumRadius = 36, DetonationReach = 40;
    static readonly Store<InstanceState, List<DeathZone>> Zones = new();
    static readonly Store<Player, Exposure> Exposed = new();

    sealed class DeathZone(uint id, SpawnedMonster actor, SpawnedMonster owner, (int X, int Y) at,
        double now, double growSeconds, int damagePerMinute)
    {
        public uint Id { get; } = id;
        public SpawnedMonster Actor { get; } = actor;
        public SpawnedMonster Owner { get; } = owner;
        public (int X, int Y) At { get; } = at;
        public double Created { get; } = now;
        public double GrowSeconds { get; } = growSeconds;
        public double Expires { get; set; } = now + growSeconds + 18;
        public double? Detonated { get; set; }
        public IReadOnlyDictionary<uint, int> InnerStats { get; } = new Dictionary<uint, int>
        {
            [Stat.BasePhysicalDamageTakenPerMinute] = damagePerMinute,
            [Stat.BaseLightningDamageTakenPerMinute] = damagePerMinute
        };
        public IReadOnlyDictionary<uint, int> OuterStats { get; } = new Dictionary<uint, int>
        {
            [Stat.BasePhysicalDamageTakenPerMinute] = damagePerMinute,
            [Stat.BaseColdDamageTakenPerMinute] = damagePerMinute,
            [Stat.AfflictionBossDeathZoneMovementSpeedPlusPctFinal] = -30
        };

        public double Radius(double at) => InitialRadius + (MaximumRadius - InitialRadius)
            * Math.Clamp((at - Created) / GrowSeconds, 0, 1);
    }

    sealed record Exposure(DeathZone Source, ushort Row);

    public static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8446 && effect is GrowBeam or Summon or Detonate;

    public static double CastSeconds(Player player, int effect, byte level) =>
        effect == Detonate ? 1
            : Math.Max(1, Game.GolemData.Skill(Game.SkillsFor(player), effect, level).Stats
                .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d);

    static bool Active(Player player, DeathZone zone, double now) => zone.Detonated is null && now < zone.Expires
        && !zone.Owner.Dead && zone.Owner.Life > 0 && !zone.Actor.Dead
        && player.Area.Monsters.TryGetValue(zone.Id, out var actor) && actor == zone.Actor;

    static DeathZone? Live(Player player, SpawnedMonster owner, double now) =>
        Zones.TryGetValue(player.Instance, out var zones)
            ? zones.FirstOrDefault(zone => zone.Owner == owner && Active(player, zone, now))
            : null;

    public static bool CanUse(Player player, SpawnedMonster owner, int effect, double now)
    {
        var zone = Live(player, owner, now);
        return effect switch
        {
            Summon => zone is null,
            GrowBeam => zone is not null && now - zone.Created < zone.GrowSeconds,
            Detonate => zone is not null && now - zone.Created >= zone.GrowSeconds
                && Dist(owner.Walk.Position(now), zone.At) <= DetonationReach,
            _ => true
        };
    }

    public static (uint Id, (int X, int Y) At)? Target(Player player, SpawnedMonster owner, double now) =>
        Live(player, owner, now) is { } zone ? (zone.Id, zone.At) : null;

    public static async Task Grow(Player player, uint id, SpawnedMonster owner, int action, int effect,
        (int X, int Y) aim, double seconds)
    {
        double now = AreaTime(player);
        if (Live(player, owner, now) is { } existing)
        {
            existing.Expires = Math.Max(existing.Expires, now + seconds + 4);
            return;
        }
        if (effect != Summon || Monsters.Find(ZoneVariety) is not { Supported: true } variety) return;

        var instance = player.Instance;
        var from = owner.Walk.Position(now);
        double ratio = Math.Min(1, 32 / Math.Max(1, Dist(from, aim)));
        var at = WalkableNear(player, ((int)Math.Round(from.X + (aim.X - from.X) * ratio),
            (int)Math.Round(from.Y + (aim.Y - from.Y) * ratio)));
        int damage = Math.Max(1, (int)Math.Round((owner.Attack?.Damage.AverageTotal ?? 1) * 0.12 * 60));
        var catalog = Game.SkillsFor(player);
        var explosion = BossKits.AttackFor(player, variety, owner.Level, ExplosionEffect, ExplosionSkill);
        if (catalog.FindByRow(ExplosionSkill, ExplosionEffect, owner.Level, explosion.SkillStats()) is not { } skill) return;
        await SpawnMonster(player, variety, owner.Level, MonsterRarity.Normal, at.X, at.Y,
            log: false, alone: true, scripted: true, nonBlocking: true, ownedSkills: [skill],
            shape: obj => obj with { TransitionState = 1 },
            ownedAdmission: () => MonsterActionCurrent(player, id, owner, action),
            owned: (zoneId, actor) =>
            {
                actor.DamageImmune = true;
                actor.NoRewards = true;
                Zones.GetValue(instance, _ => []).Add(new(zoneId, actor, owner, at, now, Math.Max(1, seconds), damage));
            });
    }

    public static async Task Explode(Player player, uint id, SpawnedMonster owner, int action, MonsterAttack trigger)
    {
        double now = AreaTime(player);
        if (!MonsterActionCurrent(player, id, owner, action) || !CanUse(player, owner, Detonate, now)
            || Live(player, owner, now) is not { } zone) return;
        zone.Detonated = now;
        owner.BusyUntil = Math.Max(owner.BusyUntil, now + trigger.Seconds);
        await SetMonsterTransition(player, zone.Id, zone.Actor, 0x81, "Kosis detonates an expanded death zone");
        ushort sequence = KingInMists.SequenceForAction(player, zone.Actor, swing: false)!.Value;
        var at = zone.At;
        int explosionAction = ++zone.Actor.ActionGeneration;
        if (!await SendMonsterAction(player, zone.Id, zone.Actor, explosionAction,
            () => InstanceProtocol.ActionStarted(zone.Id, at.X, at.Y, at.X, at.Y, ExplosionSkill, sequence, player.MonsterOrderFlags)))
            return;
        await AreaDelay(player, 0.4);
        if (!MonsterActionCurrent(player, id, owner, action)) return;
        var baseDamage = owner.Attack?.Damage[DamageType.Physical] ?? new DamageRange(1, 1);
        var hit = trigger with
        {
            Damage = DamagePacket.Of(DamageType.Physical, baseDamage.Min * .2, baseDamage.Max * .2)
                .Add(DamageType.Cold, baseDamage.Scale(.4)).Add(DamageType.Lightning, baseDamage.Scale(.4)),
            Effect = ExplosionEffect, AreaHitsAllPlayers = true, Spell = true, Use = null
        };
        await MonsterAreaHit(player, zone.Id, zone.Actor, hit, explosionAction, at, zone.Radius(now), sequence);
    }

    public static async Task Tick(Player player)
    {
        var instance = player.Instance;
        double now = AreaTime(player);
        DeathZone? source = null;
        ushort row = 0;
        if (Zones.TryGetValue(instance, out var zones))
        {
            bool runner = IsMonsterRunner(player);
            var position = player.Walk.Position(now);
            double closest = double.PositiveInfinity;
            foreach (var zone in zones.ToArray())
            {
                if (!Active(player, zone, now))
                {
                    if (runner && (zone.Detonated is not double spent || now >= spent + 1.2))
                    {
                        zones.Remove(zone);
                        player.Area.Monsters.Remove(zone.Id);
                        instance.World.MonsterOrigins.TryRemove(zone.Id, out _);
                        await SendWorldRemoval(player, zone.Id);
                    }
                    continue;
                }

                double distance = Dist(position, zone.At);
                double radius = zone.Radius(now);
                if (player.PlayerLife == 0 || distance > radius || distance >= closest) continue;
                closest = distance;
                source = zone;
                row = distance <= .62 * radius ? InnerBuff : OuterBuff;
            }
        }

        if (Exposed.TryGetValue(player, out var previous) && (previous.Source != source || previous.Row != row))
        {
            Exposed.Remove(player);
            await ReleasePlayerDebuff(player, previous);
        }
        if (source is not null)
        {
            var exposure = Exposed.GetValue(player, _ => new(source, row));
            await HoldPlayerDebuff(player, exposure, row, source.Id, row == InnerBuff ? source.InnerStats : source.OuterStats);
        }
    }
}
