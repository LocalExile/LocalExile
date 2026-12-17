using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MercenaryBlinkArrow = 4616, MercenaryMirrorArrow = 4623;
    const int MercenaryArrowCloneVariety = 3962, MercenaryCloneBowEffect = 469;
    const ushort MercenaryCloneBowSkill = 0x4000;

    internal static bool IsMercenaryArrowClone(int? effect) => effect is MercenaryBlinkArrow or MercenaryMirrorArrow;

    static ProjectileUse MercenaryCloneArrowFlight(ProjectileSession session, uint id, SpawnedMonster source,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo arrow, int effect, ProjectileVector from, ProjectileVector aim,
        int action, ushort sequence)
    {
        var player = session.Player;
        var area = player.Area;
        var origin = ((int)Math.Round(from.X), (int)Math.Round(from.Y));
        int fallSpeed = source.Effects[Stat.AttackSpeedPlusPct]
            + (source.Effects[Stat.ProjectileSpeedPlusPct] + source.Effects[Stat.BaseArrowSpeedPlusPct]) / 2;
        double duration = CloneArrowAirTime(.4 * attack.Seconds, fallSpeed);
        double distance = Math.Max(.001, (aim - from).Length);
        var profile = new ProjectileProfile(arrow.Metadata)
        {
            Lobbed = true, DirectDamage = false, HideVisual = true, Count = 1,
            Speed = distance / duration, Range = distance,
        };
        var owner = session.ActorKey(id, source);
        return new(profile, owner, owner, 2, from, aim)
        {
            Payload = new HostileProjectileOffense(id, source, attack, action, $"{source.Label} clone arrow")
            {
                Sequence = sequence,
                OnEnd = at => LandMercenaryCloneArrow(player, area, id, source, attack.SkillId, effect, origin, at),
            },
        };
    }

    static async Task LandMercenaryCloneArrow(Player player, GameArea area, uint id, SpawnedMonster source,
        ushort parentSkill, int effect, (int X, int Y) origin, (int X, int Y) impact)
    {
        bool Current() => ReferenceEquals(player.Area, area) && MonsterSummonerCurrentLocked(player, id, source);
        if (!Current() || Monsters.Find(MercenaryArrowCloneVariety) is not { Supported: true } variety
            || source.Variety is not { } ownerVariety) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = Get(Stat.NumberOfMonstersToSummon);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => source.Effects[key], Get);
        System.Diagnostics.Debug.Assert(count == 1 && duration > 0);
        if (count != 1 || duration <= 0) return;

        bool blink = effect == MercenaryBlinkArrow;
        (int X, int Y) cloneAt = default;
        double expires = 0;
        await SendWorldRecord(player, id, () =>
        {
            if (!Current()) return null;
            var landing = MovementLanding(player, effect, origin, impact);
            int clearance = Math.Max(0, ownerVariety.ObjectSize - 1);
            if (!player.Layout.WalkableFor(landing.X, landing.Y, clearance) || player.Barrier.Contains(landing)) return null;
            cloneAt = blink ? origin : landing;
            double now = AreaTime(player);
            expires = now + duration;
            if (!blink) return null;
            source.Walk.Teleport(landing.X, landing.Y, now);
            return InstanceProtocol.Teleport(id, landing.X, landing.Y);
        });
        if (!Current() || expires <= AreaTime(player)) return;

        var native = BossKits.AttackFor(player, ownerVariety, source.Level, MercenaryCloneBowEffect, MercenaryCloneBowSkill);
        var arrow = OrdinaryMonsterProjectileInfo(player, source, native);
        var hit = native with
        {
            Effect = MercenaryCloneBowEffect, Ranged = true, Range = Math.Max(45, native.Range), Projectile = arrow,
            Damage = source.Effects.Hit(native.Damage, source.Level),
            Seconds = source.Effects.AttackSeconds(native.Seconds, spell: false),
        };
        var skills = BossKits.SkillsOf(player, variety, source.Level, [new(MercenaryCloneBowEffect, hit, 0)])
            .Select(skill => skill with { Parent = (id, parentSkill) }).ToArray();
        if (skills.Length == 0) return;
        var looks = player.Instance.World.MonsterOrigins.TryGetValue(id, out var saved) ? saved.Object.Equipped : null;
        var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, 1, 0, true, 0, 0)
        {
            DiesWithParent = Get(Stat.MinionDiesWhenParentDies) != 0, DiesWhenParentDeleted = true,
        };
        SpawnedMonster? clone = null;
        uint actor = await SpawnMonster(player, variety, source.Level, MonsterRarity.Normal, cloneAt.X, cloneAt.Y,
            log: false, scripted: true, nonBlocking: true, ownedLooks: looks, ownedSkills: skills,
            ownedCurrent: () => Current() && AreaTime(player) < expires,
            owned: (_, body) =>
            {
                RegisterMonsterSummonLocked(body, id, source, summon);
                body.ExpiresAt = expires;
                body.Attack = null;
                clone = body;
            });
        if (actor == 0 || clone is null) return;
        _ = AreaFrames.Start(() => FireMercenaryArrowClone(player, area, actor, clone, hit, arrow));
    }

    static async Task FireMercenaryArrowClone(Player player, GameArea area, uint id, SpawnedMonster body,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo arrow)
    {
        bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, body)
            && AreaTime(player) < body.ExpiresAt;
        while (Current())
        {
            double now = AreaTime(player);
            var from = body.Walk.Position(now);
            var peers = AreaPlayers(player).ToArray();
            Player? target = peers.Where(p => body.CanFight(p) && p.PlayerLife > 0 && !p.Closed && !p.LeavingArea
                    && !InGracePeriod(p) && ReferenceEquals(p.Area, area))
                .MinBy(p => Dist(from, p.Walk.Position(now)));
            var aim = target?.Walk.Position(now) ?? from;
            if (target is null || Dist(from, aim) > attack.Range)
            {
                await AreaDelay(player, .2);
                continue;
            }

            ushort sequence = player.NextActionSequence();
            if (!await SendWorldRecord(player, id, () => Current()
                ? InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, attack.SkillId, sequence,
                    player.MonsterOrderFlags) : null)) break;
            double release = MonsterLaunchDelay(attack, .4, attack.Seconds);
            await AreaDelay(player, release);
            if (!Current()) break;
            var direction = (ProjectileSession.Vector(aim) - ProjectileSession.Vector(from)).Unit;
            ReleaseMercenaryProjectiles(player, peers, id, body, attack, arrow, null, from, direction, sequence,
                use => use with { CanEmit = Current });
            await AreaDelay(player, Math.Max(.05, attack.Seconds - release));
        }
    }
}
