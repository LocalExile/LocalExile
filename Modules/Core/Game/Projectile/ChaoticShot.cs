using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryChaoticShot = 8887, MercenaryChaoticBurst = 6943;

    internal static DamagePacket ChaoticShotDamage(DamagePacket damage, Func<uint, int> get) =>
        MonsterModEffects.ConvertHit(damage, new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos,
            get(Stat.SkillPhysicalDamagePctToConvertToChaos)));

    // GeometryAttack row 93, column __col6 = 16 cells. Read once: the arrow can release many bursts in a session.
    static readonly Lazy<int> ChaoticBurstRadius = new(() =>
    {
        int geometryId = ClientTables.Table("GrantedEffects")[MercenaryChaoticBurst].Int("SkillID");
        var table = ClientTables.TableOrNull("GeometryAttack");
        var row = table?.FirstOrDefault(row => row.Int("Id") == geometryId);
        return row?.IntOrNull("__col6") ?? 16;
    });

    static ProjectileProfile ChaoticShotProfile(ProjectileProfile profile, Func<uint, int> get, double distance)
    {
        int count = get(Stat.NumberOfProjectilesOverride);
        int variation = get(Stat.DeceleratingProjectileSpeedVariationPlusPct);
        System.Diagnostics.Debug.Assert(count == 1 && variation == 150);
        double stopRange = Math.Clamp(distance, 1, profile.Range);
        double deceleration = Math.Max(1, variation) / 100d;
        return profile with
        {
            Count = Math.Max(1, count), SpreadRadians = 0, Range = stopRange,
            ContactArea = null, EndArea = null,
            CannotChain = true, CannotFork = true, CannotSplit = true, CannotReturn = true,
            Legs = _ => new ChaoticShotLegs(stopRange, profile.Speed, deceleration),
        };
    }

    static Func<(int X, int Y), Task> ChaoticBurst(Player player, GameArea area, uint id, SpawnedMonster monster,
        MonsterCatalog.Variety variety, ushort skill, ushort sequence, int poisonChance, object? sharedShot = null)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenaryChaoticBurst, monster.Level).Stats;
        double radius = SkillArea.Radius(ChaoticBurstRadius.Value, stats.GetValueOrDefault, spell: false)
            * monster.Effects.AreaScaleFactor;
        var attack = BossKits.TriggeredHit(player, monster, variety, MercenaryChaoticBurst, skill);
        attack = attack with
        {
            Effect = MercenaryChaoticBurst, AreaRadius = radius, Ranged = true, Projectile = null,
            SharedShot = sharedShot,
            Damage = ChaoticShotDamage(attack.Damage, stats.GetValueOrDefault),
            PoisonChance = Math.Max(attack.PoisonChance, poisonChance),
        };
        return Impact;

        async Task Impact((int X, int Y) at)
        {
            if (!ReferenceEquals(player.Area, area)) return;
            HashSet<uint> struck = [];
            foreach (var peer in AreaPlayers(player).ToArray())
                await MonsterPeerAreaHit(peer, area, id, monster, attack, at, radius, sequence, hitOnce: struck,
                    current: () => MonsterAreaAlive(area, id, monster) && monster.Hostile);
        }
    }

    // The arrow loses speed linearly with distance and stops on the aim cell; the runtime advances equal legs
    // while the reported speed falls from the launch speed to the decelerated one.
    sealed class ChaoticShotLegs(double range, double speed, double variation) : IProjectileLegs
    {
        const int Segments = 8;
        int segment;
        ProjectileVector direction;

        public double Lifetime => 1 + range / Math.Max(1, speed) * (1 + variation);
        public bool EndsAfterLegs => true;

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim)
        {
            direction = (aim - from).Unit;
            return Next(from, blocked: false);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked)
        {
            double progress = segment++ / (double)Segments;
            return new(from + direction * (range / Segments), Math.Max(1, speed / (1 + variation * progress)));
        }

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked) =>
            blocked || segment >= Segments ? null : new(Next(from, blocked));
    }
}
