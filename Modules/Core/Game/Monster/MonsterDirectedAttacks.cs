using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using static Game;

internal static class MonsterDirectedAttacks
{
    internal const int BeastCleave = 7307;
    internal const int DjinnWaterBeam = 11694;

    internal const int BroodWaterWave = 6994;

    internal const int AmbrosiaIncinerate = 9502;
    internal const int AmarissaLance = 11452;
    internal const int MalachaiWave = 5257;
    internal const int MalachaiWaveHit = 5258;

    const int OriathEnforcerSunder = 5634;
    internal const int KtashFissureSlam = 12134;
    internal const int KtashFissureImpact = 5923;
    internal const int KtashSiphon = 12126;
    internal const int KtashTeeth = 10230, KtashTeethShot = 1878;
    internal const double KtashSiphonClipSeconds = 3;
    const int KtashSmallMortar = 4549, KtashMediumMortar = 4551, KtashLargeMortar = 4553;
    const string KtashSpikes = "Metadata/Effects/Spells/monsters_effects/League_Hellscape/boss_xenobyte_matriarch/fissure_01.ao";

    internal static bool Handles(int effect) => effect is BeastCleave or DjinnWaterBeam or BroodWaterWave or MalachaiWave
        or AmbrosiaIncinerate or AmarissaLance or OriathEnforcerSunder or KtashFissureSlam or KtashTeeth or GhorrAttacks.Grab or GhorrAttacks.Field or GhorrAttacks.MortarCast;

    internal static async Task Run(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (GhorrAttacks.Handles(monster.Variety, attack.Effect))
        {
            if (attack.Effect == GhorrAttacks.Field)
                await GhorrAttacks.RunField(player, id, monster, action, startsAt, duration, aim);
            else if (attack.Effect == GhorrAttacks.MortarCast)
                await GhorrAttacks.RunMortar(player, id, monster, action, startsAt, duration, origin, aim, sequence);
            else
                await GhorrAttacks.GrabWithHooks(player, id, monster, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == KtashTeeth && monster.Variety?.Row == 9377)
        {
            await KtashSpitTeeth(player, id, monster, action, startsAt, duration, origin, aim, sequence);
            return;
        }
        if (attack.Effect == KtashFissureSlam && monster.Variety?.Row == 9377)
        {
            await KtashFissures(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == OriathEnforcerSunder)
        {
            await Sunder(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == AmarissaLance)
        {
            await CracklingLance(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == AmbrosiaIncinerate)
        {
            await FireCone(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect is BroodWaterWave or MalachaiWave)
        {
            await Wave(player, id, monster, attack, action, startsAt, duration, origin, aim, sequence);
            return;
        }
        bool beam = attack.Effect == DjinnWaterBeam;
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return;
        dx /= length;
        dy /= length;
        double scale = monster.Effects.AreaScaleFactor;
        bool Inside((int X, int Y) point)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double along = x * dx + y * dy;
            if (along < 0) return false;
            return beam ? along <= 85 * scale && Math.Abs(x * dy - y * dx) <= 5 * scale
                : x * x + y * y <= 15 * scale * (15 * scale);
        }

        // The djinn's three waterjet_01 contact keys, relative to its 3-second base cast.
        double[] fractions = beam ? [1.495 / 3, 1.795 / 3, 2.108 / 3] : [0.5];
        foreach (double fraction in fractions)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            var peers = player.Instance.Presence.PlayersExcept(player.Id);
            await Task.WhenAll(peers.Prepend(player)
                .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, player.Instance))
                .Select(target => ArenaHazards.Hit(target, id, monster, attack, Inside,
                    () => MonsterActionCurrent(player, id, monster, action))));
        }
    }

    internal static bool IsKtashVomitMortar(int effect) =>
        effect is KtashSmallMortar or KtashMediumMortar or KtashLargeMortar;

    internal static MonsterAttack? KtashVomitMortar(Player player, MonsterCatalog.Variety variety, byte level,
        int effect, ushort skillId)
    {
        var (size, radius, maximum) = effect switch
        {
            KtashSmallMortar => ("Small", 7, 50),
            KtashMediumMortar => ("Medium", 11, 75),
            _ => ("Large", 23, 85),
        };
        string art = $"Metadata/Projectiles/HellscapeDemonBossMortar{size}";
        if (SkillsFor(player).Projectile(art) is not { } projectile) return null;
        var shot = new SkillCatalog.MonsterProjectileInfo(art, projectile.Speed, true, 2) { AreaRadius = radius };
        return HellscapeProjectile(player, variety, level, effect, skillId, shot, maximum);
    }

    internal static MonsterAttack? KtashTeethPayload(Player player, MonsterCatalog.Variety variety, byte level,
        ushort skillId)
    {
        const string art = "Metadata/Projectiles/HellscapeBossTeethProjectile";
        return SkillsFor(player).Projectile(art) is { } projectile
            ? HellscapeProjectile(player, variety, level, KtashTeethShot, skillId, new(art, projectile.Speed, false, 2), 40)
            : null;
    }

    static async Task KtashSpitTeeth(Player player, uint id, SpawnedMonster monster, int action, double startsAt,
        double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        var payload = monster.Kit.FirstOrDefault(skill => skill.Effect == KtashTeethShot)?.Attack;
        if (payload?.Projectile is not { } shot) return;
        const double nativeSeconds = 1.733;
        ContactPoint[] mouth =
        [
            new(43.3633f, -86.5245f, -159.1600f), new(37.8303f, -116.0880f, -147.2270f),
            new(27.4541f, -132.7210f, -142.2710f), new(18.3801f, -144.8560f, -140.4900f),
            new(8.90994f, -153.4360f, -147.5430f), new(5.35504f, -151.5530f, -162.8300f),
            new(4.93012f, -144.1460f, -179.1400f), new(6.13174f, -133.1630f, -192.2190f),
        ];
        var direction = GroundSlamWave.Direction(origin, aim);
        for (int index = 0; index < mouth.Length; index++)
        {
            double fraction = (1.123 + .033 * index) / nativeSeconds;
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            double angle = (15 - 30.0 * index / (mouth.Length - 1)) * Math.PI / 180;
            var tooth = payload with { Release = new("spit_01", fraction, mouth[index], false) };
            double x = direction.X * Math.Cos(angle) - direction.Y * Math.Sin(angle);
            double y = direction.X * Math.Sin(angle) + direction.Y * Math.Cos(angle);
            var target = ((int)Math.Round(origin.X + x * tooth.Range), (int)Math.Round(origin.Y + y * tooth.Range));
            LaunchMonsterProjectile(player, id, monster, tooth, shot, action, orderedAim: target, sequence: sequence);
        }
    }

    internal static MonsterAttack HellscapeProjectile(Player player, MonsterCatalog.Variety variety, byte level, int effect,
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

    internal static async Task KtashVomit(Player player, uint id, SpawnedMonster monster, int action,
        double startsAt, double duration, (int X, int Y) aim, ushort sequence)
    {
        // blood_siphon_01 ends in a general mortar key followed by the smaller mouth emissions.
        (double Time, int Effect, int Minimum)[] keys =
        [
            (2.49000, KtashLargeMortar, 45),
            (2.61510, KtashSmallMortar, 15),
            (2.64954, KtashMediumMortar, 25),
            (2.69332, KtashSmallMortar, 15),
            (2.70065, KtashMediumMortar, 25),
            (2.72942, KtashSmallMortar, 15),
        ];
        foreach (var (at, effect, minimum) in keys)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * at / KtashSiphonClipSeconds)) return;
            var payload = monster.Kit.FirstOrDefault(skill => skill.Effect == effect)?.Attack;
            if (payload?.Projectile is not { } shot) continue;
            var origin = monster.Walk.Position(AreaTime(player));
            var direction = GroundSlamWave.Direction(origin, aim);
            double distance = Math.Clamp(ArenaHazards.Distance(origin, aim), minimum, payload.Range);
            var landing = ((int)Math.Round(origin.X + direction.X * distance), (int)Math.Round(origin.Y + direction.Y * distance));
            LaunchMonsterProjectile(player, id, monster, payload, shot, action, orderedAim: landing, sequence: sequence);
        }
    }

    internal static MonsterAttack KtashSlamAttack(Player player, byte level, MonsterAttack attack)
    {
        int conversion = ArenaHazards.Stat(player, attack.Effect ?? KtashFissureSlam, level, Stat.SkillPhysicalDamagePctToConvertToFire);
        int ashChance = ArenaHazards.Stat(player, KtashFissureSlam, level, Stat.CoverInAshOnHitPct);
        var ash = new MonsterDebuffSpec(CoveredInAshBuffRow, new Dictionary<uint, int>
        {
            [Stat.FireDamageTakenPlusPct] = CoveredInAshFireTakenPct,
            [Stat.BaseMovementVelocityPlusPct] = -20,
        }, HitDebuffSeconds);
        return attack with
        {
            Damage = attack.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, conversion)),
            HitDebuffs = ashChance == 100 ? [.. attack.HitDebuffs, ash] : attack.HitDebuffs,
            AreaHitsAllPlayers = true,
        };
    }

    static async Task KtashFissures(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        const double castSeconds = 3.733, slamKey = 1.34192, spikeSpacing = 9;
        double sinceSlam = startsAt + duration * slamKey / castSeconds;
        if (!await WaitMonsterActionTime(player, id, monster, action, sinceSlam)) return;

        var instance = player.Instance;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance);
        bool Current() => MonsterActionCurrent(player, id, monster, action);
        var contacts = new ConcurrentDictionary<uint, byte>();
        Task Contact(MonsterAttack hit, Func<(int X, int Y), bool> inside) =>
            Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present)
                .Select(peer => ArenaHazards.Hit(peer, id, monster, hit, inside, () => Present(peer) && Current(),
                    firstContact: target => contacts.TryAdd(target, 0))));
        int Floor(int x, int y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH
            && player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y)) ? 1 : 0;
        var direction = GroundSlamWave.Direction(origin, aim);
        double facing = Math.Atan2(direction.Y, direction.X);
        var centre = (X: (int)Math.Round(origin.X + direction.X * 9), Y: (int)Math.Round(origin.Y + direction.Y * 9));
        double scale = monster.Effects.AreaScaleFactor;
        if (!ClientPathfinder.LineBelow(origin, centre, Floor, 1))
            await Contact(attack, point => ArenaHazards.Distance(centre, point) <= 12 * scale
                && !ClientPathfinder.LineBelow(centre, point, Floor, 1));

        var impact = monster.Kit.FirstOrDefault(skill => skill.Effect == KtashFissureImpact)?.Attack;
        if (impact is null) return;
        int lanes = 1 + ArenaHazards.Stat(player, KtashFissureSlam, monster.Level, Stat.NumberOfAdditionalProjectiles);
        int spikes = ArenaHazards.Stat(player, KtashFissureSlam, monster.Level, Stat.UpheavalNumberOfSpikes);
        double arc = ArenaHazards.Stat(player, KtashFissureSlam, monster.Level, Stat.TotalProjectileSpreadAngleOverride) * Math.PI / 180;
        var angles = Enumerable.Range(0, lanes).Select(lane => facing + arc * (lane / (double)Math.Max(1, lanes - 1) - .5)).ToArray();
        for (int step = 1; step <= spikes; step++)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, sinceSlam + duration * .20 * step / castSeconds)) return;
            double distance = spikeSpacing * step;
            List<(int X, int Y)> nodes = [];
            foreach (double angle in angles)
            {
                var point = (X: (int)Math.Round(origin.X + Math.Cos(angle) * distance),
                    Y: (int)Math.Round(origin.Y + Math.Sin(angle) * distance));
                if (ClientPathfinder.LineBelow(origin, point, Floor, 1)) continue;
                nodes.Add(point);
                uint visualId = player.TakeObjectId();
                var effect = new EffectObject(point.X, point.Y, KtashSpikes);
                await SendWorldCreate(player, visualId, () => InstanceEntities.CreateObject(visualId,
                    InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()), null, wake: true, awaitBirth: false);
                SendAfter(player, 1, () => Present(player) ? SendWorldRemoval(player, visualId, null) : Task.CompletedTask);
            }
            if (nodes.Count > 0)
                await Contact(impact, point => nodes.Any(node => ArenaHazards.Distance(node, point) <= 6 * scale
                    && !ClientPathfinder.LineBelow(node, point, Floor, 1)));
        }
    }

    static async Task Sunder(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * (attack.Release?.Fraction ?? .5))) return;

        var stats = GolemData.Skill(SkillsFor(player), OriathEnforcerSunder, monster.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double areaScale = monster.Effects.AreaScaleFactor;
        double halfWidth = SkillArea.Radius(9, Get, spell: false) * areaScale;
        double radius = SkillArea.Radius(12, Get, spell: false) * areaScale;
        double length = ArenaHazards.Distance(origin, aim);
        if (length <= 0 || halfWidth <= 0) return;
        double dx = (aim.X - origin.X) / length, dy = (aim.Y - origin.Y) / length;
        double reach = Math.Max(length, attack.Range);
        var instance = player.Instance;
        int Floor(int x, int y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH
            && player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y)) ? 1 : 0;
        var end = ((int)Math.Round(origin.X + dx * reach), (int)Math.Round(origin.Y + dy * reach));
        if (ClientPathfinder.LineBelow(origin, end, Floor, 1, out var lastFloor))
            reach = ArenaHazards.Distance(origin, lastFloor);

        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance);
        bool InWave((int X, int Y) point)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double along = x * dx + y * dy;
            return along >= 0 && along <= reach && Math.Abs(x * dy - y * dx) <= halfWidth;
        }

        var peers = instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present).ToArray();
        var emitters = new ConcurrentDictionary<uint, (int X, int Y)>();
        await Task.WhenAll(peers.Select(peer => ArenaHazards.Hit(peer, id, monster, attack, InWave,
            () => Present(peer) && MonsterActionCurrent(player, id, monster, action),
            acceptedContact: (target, point) => { emitters.TryAdd(target, point); })));

        double more = Math.Max(0, 1 + Get(Stat.ShockwaveSlamExplosionDamagePlusPctFinal) / 100d);
        if (more <= 0 || radius <= 0) return;
        var shockwave = attack with { Damage = attack.Damage.Scale(more) };
        foreach (var (emitter, centre) in emitters.OrderBy(pair => pair.Key))
        {
            if (!Present(player)) return;
            uint visualId = player.TakeObjectId();
            var art = new EffectObject(centre.X, centre.Y, "Metadata/Effects/Spells/shockwave_slam/shockwaveslam_pulse.ao");
            await SendWorldCreate(player, visualId, () => InstanceEntities.CreateObject(visualId,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), art.Blob()), null, wake: true, awaitBirth: false);
            SendAfter(player, 1, () => Present(player) ? SendWorldRemoval(player, visualId, null) : Task.CompletedTask);
            await Task.WhenAll(peers.Select(peer => ArenaHazards.Hit(peer, id, monster, shockwave,
                point => ArenaHazards.Distance(centre, point) <= radius && !ClientPathfinder.LineBelow(centre, point, Floor, 1),
                () => Present(peer), firstContact: target => target != emitter)));
        }
    }

    sealed class LanceIntensity
    {
        internal int Stacks;
        internal double Time;
        internal (double Moving, int Teleports) Travel;
    }

    static readonly RuleTable<SpawnedMonster, LanceIntensity> LanceStacks = new();

    static async Task CracklingLance(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (!await WaitMonsterActionTime(player, id, monster, action,
            startsAt + duration * (attack.Release?.Fraction ?? .6))) return;
        double now = AreaTime(player);
        var own = GolemData.Skill(SkillsFor(player), AmarissaLance, monster.Level).Stats;
        var state = LanceStacks.GetValue(monster, _ => new LanceIntensity());
        var travel = monster.Walk.ObserveTravel(now);
        int stacks = state.Stacks;
        if (travel.Teleports != state.Travel.Teleports || now - state.Time > 4) stacks = 0;
        else
        {
            const double movingLossInterval = .5;
            stacks = Math.Max(0, stacks - (int)((travel.Moving - state.Travel.Moving) / movingLossInterval));
        }
        state.Travel = travel;
        state.Time = now;
        state.Stacks = Math.Min(3, stacks + 1);

        Func<uint, (int X, int Y), bool>? covers = null;
        double damageScale = 1;
        ProjectilesFor(player).ReleaseCracklingLance(AmarissaLance, own, monster.Effects.Stats, origin, aim, (_, hit, more) =>
        {
            covers = hit;
            damageScale = more;
        }, stacks);
        if (covers is not { } inside) return;
        var applied = attack with { Damage = attack.Damage.Scale(damageScale) };
        var instance = player.Instance;
        await Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
            .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, instance))
            .Select(target => ArenaHazards.Hit(target, id, monster, applied, point => inside(target.Id, point),
                () => MonsterActionCurrent(player, id, monster, action))));
    }

    static async Task FireCone(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        var stats = GolemData.Skill(SkillsFor(player), AmbrosiaIncinerate, monster.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        static double DamageScale(int percent) => Math.Max(0, 1 + percent / 100d);
        int maximum = Math.Clamp(Get(Stat.ExpandingFireConeMaximumNumberOfStages), 1, 32);
        int extraRadius = Get(Stat.ExpandingFireConeRadiusPlusPerStage);
        int radiusLimit = Get(Stat.ExpandingFireConeRadiusLimit);
        int extraAngle = Get(Stat.ExpandingFireConeAnglePlusPctPerStage);
        int stageDamage = Get(Stat.FlamethrowerDamagePlusPctPerStageFinal);
        var direction = GroundSlamWave.Direction(origin, aim);
        var instance = player.Instance;
        bool Current() => MonsterActionCurrent(player, id, monster, action);

        for (int stage = 1; stage <= maximum; stage++)
        {
            double at = startsAt + duration * (stage - .5) / maximum;
            if (!await WaitMonsterActionTime(player, id, monster, action, at)) return;
            await Pulse(stage, release: false);
        }
        if (await WaitMonsterActionTime(player, id, monster, action, startsAt + duration))
            await Pulse(maximum, release: true);

        Task Pulse(int stage, bool release)
        {
            double length = (25 + Math.Min(radiusLimit, stage * extraRadius)) * monster.Effects.AreaScaleFactor;
            double angle = 15 * (1 + Math.Clamp(stage * extraAngle, 0, 300) / 100d);
            double hitMore = release ? DamageScale(Get(Stat.ExpandingFireConeReleaseHitDamagePlusPctFinal)) : 1;
            var ailments = attack.Ailments;
            if (release)
            {
                length *= 1.4;
                int ignite = Get(Stat.ExpandingFireConeReleaseIgniteDamagePlusPctFinal);
                if (ignite == 0) ignite = Get(Stat.GrantExpandingFireConeReleaseIgniteDamagePlusPctFinal);
                ailments = ailments with
                {
                    IgniteChance = Get(Stat.ExpandingFireConeFinalWaveAlwaysIgnite) != 0 ? 100 : ailments.IgniteChance,
                    IgniteDamageFinalPct = hitMore > 0
                        ? (int)Math.Round((100 + ailments.IgniteDamageFinalPct) * DamageScale(ignite) / hitMore - 100)
                        : ailments.IgniteDamageFinalPct,
                };
            }
            var pulse = attack with
            {
                Damage = attack.Damage.Scale(DamageScale(stage * stageDamage) * hitMore),
                Ailments = ailments,
            };
            return Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, instance))
                .Select(target => ArenaHazards.Hit(target, id, monster, pulse,
                    point => GroundSlamWave.Covers(direction, origin, point, angle, length), Current)));
        }
    }

    static async Task Wave(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        bool malachai = attack.Effect == MalachaiWave;
        if (ClientTables.TableOrNull("GeometryAttack")?.Row(malachai ? 405 : 318) is not { } row) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        if (direction == default) return;
        double scale = monster.Effects.AreaScaleFactor;
        double length = row.Int("__col6") * scale;
        double halfWidth = row.Int("__col7") * scale / 2;
        double speed = (double)row.Int("__col3") / WorldUnits.PerCell;
        if (length <= 0 || speed <= 0 || !malachai && halfWidth <= 0) return;

        double released = startsAt + duration * (attack.Release?.Fraction ?? .6);
        double edge = Math.Cos(row.Int("__col23") * Math.PI / 360);
        if (malachai)
        {
            if (monster.Kit.FirstOrDefault(entry => entry.Effect == MalachaiWaveHit)?.Attack is not { } child
                || !await WaitMonsterActionTime(player, id, monster, action, released)) return;
            if (!await SendMonsterAction(player, id, monster, action, () =>
                InstanceProtocol.InstantAction(id, child.SkillId, aim.X, aim.Y, origin,
                    sequence: sequence, triggered: true), null)) return;
            attack = child;
        }
        monster.BusyUntil = Math.Max(monster.BusyUntil, released + length / speed + player.LockstepActionTail);
        var instance = player.Instance;
        double previous = -1;
        for (double offset = 0; previous < length; offset += .1)
        {
            double front = Math.Min(length, offset * speed);
            if (!await WaitMonsterActionTime(player, id, monster, action, released + offset)) return;
            bool Inside((int X, int Y) target)
            {
                double x = target.X - origin.X, y = target.Y - origin.Y;
                double along = x * direction.X + y * direction.Y;
                if (malachai)
                {
                    double distance = Math.Sqrt(x * x + y * y);
                    return distance > previous && distance <= front && along >= distance * edge;
                }
                return along >= 0 && along > previous && along <= front
                    && Math.Abs(x * direction.Y - y * direction.X) <= halfWidth;
            }

            await Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, instance))
                .Select(target => ArenaHazards.Hit(target, id, monster, attack, Inside,
                    () => MonsterActionCurrent(player, id, monster, action))));
            previous = front;
        }
    }
}
