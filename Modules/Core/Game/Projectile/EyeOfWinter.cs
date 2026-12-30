using GameServer.Core.Projectiles;

public static partial class Game
{
    const string EyeProjectile = "Metadata/Projectiles/FrozenSphere";
    const string EyeShardProjectile = "Metadata/Projectiles/FrozenSphereShard";

    static void ReleaseEyeVolley(Player player, Player[] peers, uint id, SpawnedMonster source,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo projectile, (int X, int Y) at,
        ProjectileVector direction, ushort sequence, Func<ProjectileUse, ProjectileUse>? configure = null)
    {
        var area = player.Area;
        int action = source.ActionGeneration;
        if (sequence == MonsterActionSequence) sequence = source.Sequence;
        var origin = ProjectileSession.Vector(at);
        var aim = ((int)Math.Round(origin.X + direction.X * 10), (int)Math.Round(origin.Y + direction.Y * 10));
        var shot = attack with { Projectile = projectile, Ranged = true, AreaRadius = 0 };
        var party = new PartyShot();
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea || peer.PendingTransfer is not null || peer.Immune
                || peer.PlayerUpdatesState is not PlayerUpdatesState updates || !ReferenceEquals(peer.Area, area)) continue;
            ProjectileSession peerSession;
            try { peerSession = ProjectilesFor(peer); }
            catch (OperationCanceledException) { continue; }
            peerSession.Enqueue(() => AsPlayer(peer, updates, () =>
            {
                using var mutation = ProjectileMutation(peer);
                if (!ReferenceEquals(peer.Area, area) || !MonsterPresent(peer, id, source)
                    || !MonsterActionCurrent(peer, id, source, action)
                    || !source.CanFight(peer) || peer.Paused || peer.PlayerLife == 0 || InGracePeriod(peer))
                    return Task.CompletedTask;
                var session = EncounterProjectiles(peer);
                var use = MonsterProjectileUse(session, id, source, shot, projectile, action,
                    orderedAim: aim, sequence: sequence, releasedFrom: at);
                use = use with
                {
                    Origin = origin, Aim = origin + direction,
                };
                if (use.Payload is HostileProjectileOffense own)
                    use = use with { Payload = own with { Attack = party.For(own.Attack, peer) } };
                session.ReleaseNow(configure?.Invoke(use) ?? use);
                return Task.CompletedTask;
            }));
        }
    }

    const int MercenaryEyeOfWinterEffect = 12083;

    static void ReleaseMercenaryEyeOfWinter(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo projectile, (int X, int Y) aim, ushort sequence)
    {
        var skills = SkillsFor(player);
        var stats = GolemData.Skill(skills, MercenaryEyeOfWinterEffect, source.Level).Stats;
        int Own(uint key) => stats.GetValueOrDefault(key);
        var from = source.Walk.Position(AreaTime(player));
        var direction = (ProjectileSession.Vector(aim) - ProjectileSession.Vector(from)).Unit;
        var offset = direction * NativeProjectileForwardCells(Own, release: null);
        int variation = skills.ArtVariation(MercenaryEyeOfWinterEffect);
        ReleaseEyeVolley(player, AreaPlayers(player).ToArray(), id, source, attack, projectile,
            from, direction, sequence, use =>
            {
                var profile = EyeOfWinterProfile("EyeOfWinterMercenary", Own, use.Profile.Speed);
                var travel = profile.TravelEmission!;
                var end = profile.EndEmission!;
                System.Diagnostics.Debug.Assert(!profile.DirectDamage && end.Waves?.Count == Own(Stat.EyeOfWinterBaseExplosionShards));
                var shard = travel.Child with { Id = Art.Projectile(EyeShardProjectile, variation) };
                return use with
                {
                    Origin = use.Origin + offset,
                    Aim = use.Aim + offset,
                    ProjectileTargets = null,
                    Profile = profile with
                    {
                        Id = Art.Projectile(EyeProjectile, variation),
                        TravelEmission = travel with { Child = shard },
                        EndEmission = end with { Child = shard },
                    },
                };
            });
    }

    static void RegisterEyeOfWinter(Dictionary<string, ProjectileSkillDefinition> definitions)
    {
        foreach (string effect in new[] { "EyeOfWinter", "EyeOfWinterAltX", "EyeOfWinterAltY" })
            definitions[effect] = new(EyeProjectile, new((get, speed, _) => EyeOfWinterProfile(effect, get, speed)))
            {
                SpecializeRelease = (context, use) =>
                {
                    ProjectileEmissionRecipe? ArtFor(ProjectileEmissionRecipe? recipe) => recipe is null ? null
                        : recipe with { Child = recipe.Child with { Id = Art.Projectile(EyeShardProjectile, context.Variation) } };
                    return use with { Profile = use.Profile with
                    {
                        TravelEmission = ArtFor(use.Profile.TravelEmission),
                        EndEmission = ArtFor(use.Profile.EndEmission),
                    } };
                },
            };
    }

    public static ProjectileProfile EyeOfWinterProfile(string effect, Func<uint, int> get, double speed)
    {
        bool finalOnly = effect == "EyeOfWinterAltX";
        bool travelOnly = get(Stat.EyeOfWinterCountShardsWhileFlyingInstead) != 0;
        int nativeCount = Math.Max(1, get(Stat.EyeOfWinterBaseExplosionShards));
        int ChildStat(uint stat) => stat == Stat.BaseNumberOfProjectiles ? nativeCount : get(stat);
        // Projectiles.dat gives 300 world units/s for the eye and 800 for each shard.
        double shardSpeed = speed * (800d / 300);
        long shardLife = ProjectileRuntime.Time(.8);
        var child = GatewayProjectileDefaults.Resolve(EyeShardProjectile, ChildStat, shardSpeed, attack: false) with
        {
            Lifetime = shardLife,
            HitRule = new(ProjectileHitScope.Projectile),
            LifetimeDamageGainPercent = get(Stat.FreezingPulseDamagePlusPctFinalAtLongRange),
        };
        int count = get(Stat.MaximumNumberOfProjectilesToFireIs1) != 0 ? 1 : child.Count;
        child = child with { Count = 1 };

        // The durations and emission cadence are local estimates. The count sinks and variant stages
        // come from the active skill: bonus shards belong to the last spiral, or to Transience's flight.
        long interval = ProjectileRuntime.Time(.1 / Math.Max(.01, 1 + get(Stat.EyeOfWinterSpiralFireFrequencyPlusPct) / 100d));
        long fast = ProjectileRuntime.Time(.016);
        return GatewayProjectileDefaults.Create(EyeProjectile, get, speed) with
        {
            Count = 1,
            DirectDamage = false,
            CannotPierce = true,
            CannotChain = true,
            CannotSplit = true,
            CannotFork = true,
            CannotReturn = child.CannotReturn,
            Returns = child.Returns,
            ReturnChancePercent = child.ReturnChancePercent,
            ReturnSpeedMultiplier = child.ReturnSpeedMultiplier,
            Range = Math.Min(SystemSettings.Default.ProjectileMaximumRangeCells,
                get(Stat.ProjectileMaximumRangeOverride) is > 0 and var range ? range : int.MaxValue),
            ReturnOvershoot = 0,
            Lifetime = travelOnly ? interval * count + 1 : ProjectileRuntime.Time(2),
            TravelEmission = finalOnly ? null : new(child, Radial: true, Interval: interval)
                { TravelGroups = travelOnly ? count : null },
            EndEmission = travelOnly ? null : new(child, Radial: true)
            {
                EndReasons = new HashSet<ProjectileEndReason>
                    {
                        ProjectileEndReason.Distance, ProjectileEndReason.Lifetime,
                        ProjectileEndReason.Terrain, ProjectileEndReason.Returned,
                    },
                Waves = [.. Enumerable.Range(0, count).Select(i => (i * fast, 1))],
            },
        };
    }
}
