using System.Runtime.CompilerServices;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

internal static class BeidatProjectiles
{
    static MonsterAttack HellscapeProjectile(Player player, MonsterCatalog.Variety variety, byte level, int effect,
        ushort skillId, SkillCatalog.MonsterProjectileInfo shot, double reach)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, skillId);
        var native = GolemData.Skill(SkillsFor(player), effect, level);
        var damage = attack.Damage;
        if (damage.IsZero && Monsters.BaseDamage(variety, level) is { } baseDamage)
            damage = DamagePacket.Of(DamageType.Physical, baseDamage.Min, baseDamage.Max).Scale(native.Multiplier);
        var conversion = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire,
            native.Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire));
        return attack with
        {
            Effect = effect, ReleaseEffect = effect, Ranged = true, Range = reach, Projectile = shot,
            Damage = damage.Convert(conversion).Round(),
        };
    }

    internal const int AxeThrow = 8247, Snipe = 3842, SnipeImpact = 7333;
    const double SnipeClipSeconds = 3.166, SnipeRange = 75;
    const int LeftAxe = 3843, RightAxe = 3844, AxeImpact = 7332;
    const double GroundSeconds = 3;
    static readonly ConditionalWeakTable<SpawnedMonster, long[]> ThrowGenerations = new();

    sealed record Axe(int Effect, string Path, string State, double Contact, double Forward, double Side);
    static readonly Axe[] Axes =
    [
        new(LeftAxe, "Metadata/Projectiles/HellscapePaleBossThrownAxe", "no_axe1_ground", .459824, 119.722, 9.54943),
        new(RightAxe, "Metadata/Projectiles/HellscapePaleBossThrownAxe2", "no_axe2_ground", .844208, 127.832, -1.55106),
    ];

    internal static bool IsAxeChild(int effect) => effect is LeftAxe or RightAxe or AxeImpact;

    internal static IEnumerable<MonsterAttack> AxeChildren(Player player, MonsterCatalog.Variety variety, byte level, ushort first)
    {
        foreach (var axe in Axes)
        {
            if (SkillsFor(player).Projectile(axe.Path) is not { } projectile) yield break;
            var shot = new SkillCatalog.MonsterProjectileInfo(axe.Path, projectile.Speed, false, 2);
            yield return HellscapeProjectile(player, variety, level, axe.Effect, first++, shot, 55);
        }
        var impact = BossKits.AttackFor(player, variety, level, AxeImpact, first);
        yield return impact with { Effect = AxeImpact, AreaRadius = 13, AreaHitsAllPlayers = true };
    }

    internal static async Task ThrowAxes(Player player, uint id, SpawnedMonster boss, int action,
        double start, double seconds, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (boss.Kit.FirstOrDefault(skill => skill.Effect == AxeImpact)?.Attack is not { } impact) return;
        var generations = ThrowGenerations.GetValue(boss, _ => new long[Axes.Length]);
        await SetMonsterStateAsync(player, id, boss, [(Axes[0].State, 1), (Axes[1].State, 1)]);
        var facing = GroundSlamWave.Direction(origin, aim);
        var forward = new ProjectileVector(facing.X, facing.Y);
        var right = new ProjectileVector(facing.Y, -facing.X);
        double distance = Math.Clamp(ArenaHazards.Distance(origin, aim), 15, 55);
        for (int i = 0; i < Axes.Length; i++)
        {
            int index = i;
            var axe = Axes[index];
            if (boss.Kit.FirstOrDefault(skill => skill.Effect == axe.Effect)?.Attack is not { Projectile: { } shot } payload)
                continue;
            if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * axe.Contact / 1.333)) return;
            var from = new ProjectileVector(origin.X, origin.Y) + forward * (axe.Forward / WorldUnits.PerCell)
                + right * (axe.Side / WorldUnits.PerCell);
            var direction = forward.Rotate((i == 0 ? -10 : 10) * Math.PI / 180);
            var to = from + direction * distance;
            long generation = Interlocked.Increment(ref generations[index]);
            var releasedFrom = Cell(from);
            var target = Cell(to);
            var session = ProjectilesFor(player);
            var instance = player.Instance;
            session.Advance();
            session.Schedule(session.Runtime.Now, () => MonsterActionCurrent(player, id, boss, action), () =>
            {
                var use = MonsterProjectileUse(session, id, boss, payload, shot, action, orderedAim: target,
                    sequence: sequence, releasedFrom: releasedFrom);
                var offense = (HostileProjectileOffense)use.Payload!;
                return use with
                {
                    Profile = use.Profile with { Range = distance, Count = 1 },
                    Payload = offense with
                    {
                        Presentation = (offense.Presentation ?? new()) with { ImpactLifetime = ProjectileRuntime.Time(GroundSeconds) },
                        OnEnd = end => Land(player, instance, id, boss, axe, impact, end, sequence,
                            () => Volatile.Read(ref generations[index]) == generation),
                    },
                };
            });
        }
    }

    internal static (MonsterAttack Shot, MonsterAttack Impact)? SnipeAttacks(Player player, MonsterCatalog.Variety variety,
        byte level, ushort skillId)
    {
        const string path = "Metadata/Projectiles/HellscapePaleBossMegaSnipe";
        if (SkillsFor(player).Projectile(path) is not { } projectile) return null;
        var info = new SkillCatalog.MonsterProjectileInfo(path, projectile.Speed, false, 2);
        var shot = HellscapeProjectile(player, variety, level, Snipe, skillId, info, SnipeRange);
        var impact = BossKits.AttackFor(player, variety, level, SnipeImpact, (ushort)(skillId + 1));
        shot = ConvertLightning(shot, Snipe) with { Seconds = SnipeClipSeconds };
        impact = ConvertLightning(impact, SnipeImpact) with
        {
            Effect = SnipeImpact, AreaRadius = 13, AreaHitsAllPlayers = true,
        };
        return (shot, impact);

        MonsterAttack ConvertLightning(MonsterAttack attack, int effect)
        {
            var native = GolemData.Skill(SkillsFor(player), effect, level);
            int conversion = native.Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToLightning);
            var damage = attack.Damage;
            if (damage.IsZero && Monsters.BaseDamage(variety, level) is { } baseDamage)
                damage = DamagePacket.Of(DamageType.Physical, baseDamage.Min, baseDamage.Max).Scale(native.Multiplier);
            return attack with
            {
                Damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Lightning, conversion)).Round(),
            };
        }
    }

    internal static async Task FireSnipe(Player player, uint id, SpawnedMonster boss, MonsterAttack attack, int action,
        double start, double seconds, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (attack.Projectile is not { } shot
            || boss.Kit.FirstOrDefault(skill => skill.Effect == SnipeImpact)?.Attack is not { } impact) return;
        double facingEnd = start + seconds * 2.337690 / SnipeClipSeconds;
        if (!await WaitMonsterActionTime(player, id, boss, action, facingEnd)) return;
        var lockedAim = player.Walk.Position(facingEnd);
        if (lockedAim == origin) lockedAim = aim;
        var facing = GroundSlamWave.Direction(origin, lockedAim);
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * 2.499600 / SnipeClipSeconds)) return;
        var direction = new ProjectileVector(facing.X, facing.Y);
        var contact = new ContactPoint(0, -113.374f, -195.858f);
        var release = new ProjectileVector(origin.X, origin.Y) + direction * contact.ForwardCells;
        var from = Cell(release);
        var target = Cell(release + direction * SnipeRange);
        var session = ProjectilesFor(player);
        var instance = player.Instance;
        session.Advance();
        session.Schedule(session.Runtime.Now, () => MonsterActionCurrent(player, id, boss, action), () =>
        {
            var use = MonsterProjectileUse(session, id, boss, attack, shot, action, orderedAim: target, sequence: sequence,
                releasedFrom: from);
            var offense = (HostileProjectileOffense)use.Payload!;
            return use with
            {
                Profile = use.Profile with { Pierce = -1, Chain = 0, TerrainChainChance = 0, Count = 1, Range = SnipeRange },
                Payload = offense with
                {
                    Presentation = (offense.Presentation ?? new()) with { LaunchHeight = contact.HeightSteps },
                    OnEnd = end => Impact(player, instance, id, boss, impact, end, sequence,
                        () => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss)),
                },
            };
        });
    }

    static (int X, int Y) Cell(ProjectileVector at) => ((int)Math.Round(at.X), (int)Math.Round(at.Y));

    static async Task Land(Player player, InstanceState instance, uint id, SpawnedMonster boss,
        Axe axe, MonsterAttack impact, (int X, int Y) at, ushort sequence, Func<bool> latestThrow)
    {
        bool Current() => latestThrow() && ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss);
        if (!Current()) return;
        await SetMonsterStateAsync(player, id, boss, axe.State, 0);
        SendAfter(player, GroundSeconds, () => Current()
            ? SetMonsterStateAsync(player, id, boss, axe.State, 1) : Task.CompletedTask);
        await Impact(player, instance, id, boss, impact, at, sequence, Current);
    }

    static async Task Impact(Player player, InstanceState instance, uint id, SpawnedMonster boss,
        MonsterAttack impact, (int X, int Y) at, ushort sequence, Func<bool> current)
    {
        if (!current()) return;
        await SendWorldRecord(player, id, InstanceProtocol.InstantAction(id, impact.SkillId,
            at.X, at.Y, at, targetObjectId: 0, sequence: sequence, triggered: true), null, still: current);
        double radius = impact.AreaRadius * boss.Effects.AreaScaleFactor;
        await Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
            .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance))
            .Select(peer => ArenaHazards.Hit(peer, id, boss, impact, point => ArenaHazards.Distance(at, point) <= radius, current)));
    }
}
