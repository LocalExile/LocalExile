using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryIceShot = 2262, MercenaryVaalIceShot = 12349;
    const int MercenarySharpshooterVariety = 3983;
    const ushort MercenarySharpshooterSkill = 0x4000;

    internal static bool IsHostileIceShot(int effect) => effect is AntalieIceShot or MercenaryIceShot or MercenaryVaalIceShot;

    sealed record MercenarySharpshooterSquad(MonsterAttack Attack, SkillCatalog.MonsterProjectileInfo Arrow, double Expires)
    {
        public readonly List<(uint Id, SpawnedMonster Body)> Members = [];
    }

    static readonly RuleTable<SpawnedMonster, MercenarySharpshooterSquad> MercenarySharpshooters = new();

    static void OnMercenaryIceShotRelease(ProjectileSession session, uint id, SpawnedMonster source, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo arrow, (int X, int Y) aim)
    {
        var player = session.Player;
        var area = player.Area;
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        bool OwnerCurrent() => ReferenceEquals(player.Area, area) && MonsterSummonerCurrentLocked(player, id, source);
        MercenarySharpshooters.TryGetValue(source, out var previous);
        if (attack.Effect == MercenaryIceShot)
        {
            if (previous is not null && now < previous.Expires)
                session.Enqueue(() => { FireMercenarySharpshooters(player, area, source, previous, aim, OwnerCurrent); return Task.CompletedTask; });
            return;
        }
        if (Monsters.Find(MercenarySharpshooterVariety) is not { Supported: true } variety) return;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryVaalIceShot, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = Math.Clamp(Get(Stat.MaximumNumberOfVaalIceShotMirages), 0, 24);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => source.Effects[key], Get,
            SkillDurationModifiers.Kinds.Vaal);
        if (count <= 0 || duration <= 0) return;

        var singleArrow = arrow with { Count = 1, SpreadRadians = 0 };
        var shot = attack with { SkillId = MercenarySharpshooterSkill, Projectile = singleArrow };
        var squad = new MercenarySharpshooterSquad(shot, singleArrow, now + duration);
        MercenarySharpshooters.AddOrUpdate(source, squad);
        var origin = source.Walk.Position(now);
        var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, count, 0, true, 0, 0)
        {
            Limit = count, DiesWithParent = true, DiesWhenParentDeleted = true,
        };
        bool Current() => OwnerCurrent() && AreaTime(player) < squad.Expires
            && MercenarySharpshooters.TryGetValue(source, out var active) && ReferenceEquals(active, squad);
        session.Enqueue(async () =>
        {
            if (!Current()) return;
            var surplus = SurplusMinionsLocked(player, id, summon, count);
            if (surplus.Count > 0) await RetireSummonedMonsters(player, surplus, "replaced by a new sharpshooter squad");
            if (!Current()) return;

            var catalog = SkillsFor(player);
            int level = catalog.MaxLevelAt(MercenaryVaalIceShot, source.Level);
            var actionStats = MonsterActionSkillStats(player, MercenaryVaalIceShot, level, shot);
            if (catalog.FindByRow(MercenarySharpshooterSkill, MercenaryVaalIceShot, level,
                [.. actionStats, (Stat.SkillUsedByMirageArcher, 1), (Stat.SkillIsNonPathing, 1),
                    (Stat.ModifiersToProjectileCountDoNotApply, 1)]) is not { } granted) return;
            var skill = granted with { Parent = (id, attack.SkillId) };
            var looks = player.Instance.World.MonsterOrigins.TryGetValue(id, out var saved) ? saved.Object.Equipped : null;
            for (int i = 0; i < count && Current(); i++)
            {
                var at = SharpshooterPosition(origin, aim, i, count, behind: true);
                uint mirage = await SpawnMonster(player, variety, source.Level, MonsterRarity.Normal, at.X, at.Y,
                    log: false, scripted: true, nonBlocking: true, ownedLooks: looks, ownedSkills: [skill], ownedCurrent: Current,
                    owned: (actor, body) =>
                    {
                        RegisterMonsterSummonLocked(body, id, source, summon);
                        body.ExpiresAt = squad.Expires;
                        body.DamageImmune = true;
                        body.Attack = null;
                        squad.Members.Add((actor, body));
                    });
                if (mirage != 0 && Current()) area.Buffs.Set(mirage, new(1748, Visual: 802, List: [0, 0, 0]));
            }
        });
    }

    static void FireMercenarySharpshooters(Player player, GameArea area, SpawnedMonster source,
        MercenarySharpshooterSquad squad, (int X, int Y) aim, Func<bool> ownerCurrent)
    {
        bool Current() => ownerCurrent() && AreaTime(player) < squad.Expires
            && MercenarySharpshooters.TryGetValue(source, out var active) && ReferenceEquals(active, squad);
        if (!Current()) return;
        int staggerMs = NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), MercenaryVaalIceShot, source.Level),
            Stat.VaalIceShotMinionDelayAttackMs);
        double stagger = Math.Max(0, staggerMs) / 1000d;
        var members = squad.Members.ToArray();
        for (int i = 0; i < members.Length; i++)
        {
            var member = members[i];
            void Schedule()
            {
                if (stagger <= 0) _ = FireMercenarySharpshooter(player, area, source, squad, member, aim, Current);
                else MonsterAreaAfter(player, area, stagger * i, () =>
                    FireMercenarySharpshooter(player, area, source, squad, member, aim, Current));
            }
            Schedule();
        }
    }

    static async Task FireMercenarySharpshooter(Player player, GameArea area, SpawnedMonster source,
        MercenarySharpshooterSquad squad, (uint Id, SpawnedMonster Body) member, (int X, int Y) aim, Func<bool> current)
    {
        var (id, body) = member;
        bool Present() => current() && MonsterPresent(player, id, body);
        if (!Present()) return;
        var peers = AreaPlayers(player).ToArray();
        var from = body.Walk.Position(AreaTime(player));
        var direction = (ProjectileSession.Vector(aim) - ProjectileSession.Vector(from)).Unit;
        ushort sequence = player.NextActionSequence();
        if (!await SendWorldRecord(player, id, () => Present()
            ? InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, MercenarySharpshooterSkill,
                sequence, player.MonsterOrderFlags) : null)) return;
        if (Present())
            ReleaseMercenaryProjectiles(player, peers, id, body, squad.Attack, squad.Arrow, null, from, direction, sequence,
                use => use with { CanEmit = Present });
    }
}
