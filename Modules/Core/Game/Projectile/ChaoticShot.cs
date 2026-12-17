using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryChaoticShot = 8887, MercenaryChaoticBurst = 6943;

    internal static DamagePacket ChaoticShotDamage(DamagePacket damage, Func<uint, int> get) =>
        damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos,
            get(Stat.SkillPhysicalDamagePctToConvertToChaos)));

    static ProjectileProfile ChaoticShotProfile(ProjectileProfile profile, Func<uint, int> get)
    {
        int count = get(Stat.NumberOfProjectilesOverride);
        int variation = get(Stat.DeceleratingProjectileSpeedVariationPlusPct);
        System.Diagnostics.Debug.Assert(count == 1 && variation == 150);
        return profile with
        {
            Count = Math.Max(1, count), SpreadRadians = 0,
            SpeedVariationPercent = Math.Clamp(variation / 2, 0, 99),
            Legs = _ => new ChaoticShotLegs(profile.Speed),
        };
    }

    static Func<(int X, int Y), Task> ChaoticBurst(Player player, GameArea area, uint id, SpawnedMonster monster,
        MonsterCatalog.Variety variety, ushort skill, ushort sequence)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenaryChaoticBurst, monster.Level).Stats;
        int geometryId = ClientTables.Table("GrantedEffects")[MercenaryChaoticBurst].Int("SkillID");
        var geometry = ClientTables.Table("GeometryAttack").FirstOrDefault(row => row.Int("Id") == geometryId);
        double radius = SkillArea.Radius(geometry.IntOrNull("__col6") ?? 16, stats.GetValueOrDefault, spell: false)
            * monster.Effects.AreaScaleFactor;
        var attack = BossKits.AttackFor(player, variety, monster.Level, MercenaryChaoticBurst, skill);
        attack = attack with
        {
            Effect = MercenaryChaoticBurst, AreaRadius = radius, Ranged = true, Projectile = null,
            Damage = ChaoticShotDamage(attack.Damage, stats.GetValueOrDefault),
        };
        return Impact;

        async Task Impact((int X, int Y) at)
        {
            if (!ReferenceEquals(player.Area, area)) return;
            HashSet<uint> struck = [];
            foreach (var peer in AreaPlayers(player).ToArray())
                await MonsterPeerAreaHit(peer, area, id, monster, attack, at, radius, sequence, hitOnce: struck);
        }
    }

    // shortcut: the native stop time is not in the tables; calibrate the 0.85 s approximation against client flight.
    sealed class ChaoticShotLegs(double speed) : IProjectileLegs
    {
        const int Segments = 8;
        const double Seconds = .85;
        ProjectileVector origin, direction;
        double launchSpeed;
        int segment;

        public double Lifetime => Seconds + 1;
        public bool EndsAfterLegs => true;
        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, speed);
        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double releasedSpeed)
        {
            origin = from;
            direction = (aim - from).Unit;
            launchSpeed = releasedSpeed;
            return Next(from, blocked: false);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked)
        {
            segment++;
            double fraction = (double)segment / Segments;
            double distance = launchSpeed * Seconds * fraction * (1 - .5 * fraction);
            double averageSpeed = launchSpeed * (1 - (segment - .5) / Segments);
            return new(origin + direction * distance, averageSpeed);
        }

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked) =>
            !blocked && segment < Segments ? new(Next(from, blocked)) : null;
    }
}
