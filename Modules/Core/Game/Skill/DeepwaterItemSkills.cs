using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string GhostCannonsEffect = "GhostCannons";
    public const string BarnacleSnapEffect = "BarnacleSnap";

    const int GhostCannonsCooldownMs = 150;
    const int GhostCannonsBaseCount = 6;
    const double GhostCannonsParallelSpan = 60.0;
    const double GhostCannonContact = 1.777;
    const double GhostCannonVisualSeconds = 2.5;
    const string GhostCannonArt = "Metadata/Effects/Spells/ghost_cannons/ghostcannon_triggered.ao";
    const string GhostCannonProjectile = "Metadata/Projectiles/GhostCannonball";
    const int BarnacleSnapBaseRadius = 18;
    const int BarnacleSnapBaseRateMs = 800;
    const int BarnacleSnapBaseDurationMs = 5_000;
    const int BarnacleSnapBaseCap = 3;

    sealed class GhostCannonCooldown
    {
        public int Epoch;
        public double ReadyAt;
    }
    static readonly RuleTable<Player, GhostCannonCooldown> GhostCannonCooldowns = new();

    sealed class ActiveBarnacle
    {
        public (int X, int Y) At;
        public double ExpiresAt;
        public double NextSnapAt;
        public double Interval;
        public int Radius;
        public ushort SkillId;
        public SupportedGem Gem = null!;
        public int Epoch;
    }

    sealed class BarnacleState(int epoch)
    {
        public readonly int Epoch = epoch;
        public readonly List<ActiveBarnacle> Active = [];
    }

    static readonly RuleTable<Player, BarnacleState> BarnacleStates = new();

    public static bool IsDeepwaterItemSkillEffect(string? effectId) =>
        effectId is GhostCannonsEffect or BarnacleSnapEffect;

    // S-438 (GhostCannons / Ghostly Artillery): fires a parallel row of fire-converted cannon projectiles on weapon attack.
    public static int TriggerGhostCannonsOnAttackLocked(Player player, AttackHand hand,
        SkillCatalog.Unarmed weapon, SkillCatalog.Unarmed? secondWeapon, (int X, int Y) aim, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        var session = ProjectilesFor(player);
        if (!session.Active) return 0;

        var cd = GhostCannonCooldowns.GetOrCreateValue(player);
        if (cd.Epoch == player.ProjectileEpoch && now < cd.ReadyAt) return 0;

        uint matchingHost = 0;
        SkillCatalog.Unarmed? matchingWeapon = null;
        CheckHand(hand == AttackHand.Off ? PlayerInventories.Offhand1 : PlayerInventories.Weapon1, weapon);
        if (matchingHost == 0 && secondWeapon is not null) CheckHand(PlayerInventories.Offhand1, secondWeapon);
        if (matchingHost == 0 || matchingWeapon is null) return 0;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { } grant && grant.Host == matchingHost && grant.EffectId == GhostCannonsEffect);
        if (source is null) return 0;

        var gem = SupportedSkill(player, source.Id);
        if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return 0;

        var skills = SkillsFor(player);
        int cdMs = skills.CooldownMs(gem.Effect, gem.Level);
        cd.Epoch = player.ProjectileEpoch;
        cd.ReadyAt = now + (cdMs > 0 ? cdMs : GhostCannonsCooldownMs) / 1000.0;

        var playerStats = CharacterPlayerStats(player);
        int baseCannons = gem.Stats.GetValueOrDefault(Stat.TriggeredGhostCannonsBaseNumberOfCannonsToFire);
        if (baseCannons <= 0) baseCannons = GhostCannonsBaseCount;
        int extraProj = Math.Max(0,
            playerStats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles)
            + gem.Stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles));
        int count = Math.Clamp(baseCannons + extraProj, 1, 24);

        var origin = player.Walk.Position(now);
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double fx = len > 0.01 ? dx / len : 1.0;
        double fy = len > 0.01 ? dy / len : 0.0;
        double px = -fy, py = fx;

        int span = gem.Stats.GetValueOrDefault(Stat.ActiveSkillAdditionalProjectilesFireParallelXDist);
        double width = span > 0 ? span : GhostCannonsParallelSpan;
        int fireConvert = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire), 0, 100);
        if (fireConvert <= 0) fireConvert = 50;

        var basePacket = matchingWeapon.LocalDamage
            ?? DamagePacket.Of(DamageType.Physical, matchingWeapon.MinDamage, Math.Max(matchingWeapon.MinDamage, matchingWeapon.MaxDamage));
        var phys = basePacket[DamageType.Physical];
        double convertedMin = phys.Min * fireConvert / 100.0;
        double convertedMax = phys.Max * fireConvert / 100.0;
        var packet = DamagePacket.Of(DamageType.Physical, phys.Min - convertedMin, phys.Max - convertedMax)
            .Add(DamageType.Fire, new(convertedMin, convertedMax));
        foreach (var type in new[] { DamageType.Fire, DamageType.Cold, DamageType.Lightning, DamageType.Chaos })
            if (!basePacket[type].IsZero) packet = packet.Add(type, basePacket[type]);

        double inc = 1 + (playerStats.GetValueOrDefault(Stat.DamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.AttackDamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.FireDamagePlusPct)) / 100.0;
        packet = packet.Scale(Math.Max(0.1, inc));

        double range = 90.0;
        var emitter = new ProjectileActorKey(player.Id, 0);
        var meta = skills.Projectile(GhostCannonProjectile);
        var profile = new ProjectileProfile(meta?.Id ?? GhostCannonProjectile)
        {
            Count = 1,
            Speed = ProjectileSpeed.CellsPerSecond(meta?.Speed ?? 1500, _ => 0, _ => 0),
            Range = range,
        };

        int epoch = player.ProjectileEpoch;
        bool Current() => CurrentGameWork && session.Active && player.ProjectileActive(epoch) && player.PlayerLife > 0;
        long startsAt = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
        float rotation = (float)Math.Atan2(fx, -fy);
        for (int i = 0; i < count; i++)
        {
            double frac = count == 1 ? 0.0 : (double)i / (count - 1) - 0.5;
            double offset = frac * width;
            int sx = (int)Math.Round(origin.X + px * offset);
            int sy = (int)Math.Round(origin.Y + py * offset);
            int tx = (int)Math.Round(sx + fx * range);
            int ty = (int)Math.Round(sy + fy * range);
            uint visual = player.TakeObjectId();
            bool created = false;
            var cannon = new EffectObject(sx, sy, GhostCannonArt) { Flags0 = EffectObject.FixedRotation, Rotation = rotation };
            player.TrackProjectileObject(visual);
            session.Create(visual, () =>
            {
                if (!Current()) return null;
                created = true;
                return InstanceEntities.CreateObject(visual, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), cannon.Blob());
            }, wake: true, log: "Ghostly Artillery cannon");
            session.Runtime.Schedule(startsAt + ProjectileRuntime.Time(GhostCannonVisualSeconds), () =>
            {
                if (player.UntrackProjectileObject(visual) && created)
                    session.WorldRecords(visual, () => [InstanceProtocol.RemoveObject(visual)],
                        log: "Ghostly Artillery cannon expires", remove: true);
            });

            // The three native buildfire clips contact between 1.764 and 1.789 seconds.
            session.Schedule(startsAt + ProjectileRuntime.Time(GhostCannonContact), Current, () =>
                new ProjectileUse(profile, new(player.Id, epoch), emitter, 1, new(sx, sy), new(tx, ty))
                {
                    Payload = new ProjectileOffense(packet, false, 10000, 500, 150, GhostCannonsEffect)
                    {
                        Effect = gem.Effect,
                        Level = gem.Level,
                        SourceSkill = source.Id,
                        WeaponAttack = false,
                    },
                });
        }

        return count;

        void CheckHand(byte row, SkillCatalog.Unarmed swinging)
        {
            var local = swinging.LocalSources;
            if (local is null) return;
            bool triggers = local.GetValueOrDefault(Stat.TriggerGhostCannonsOnAttackWithThisWeapon) != 0
                || row == PlayerInventories.Weapon1 && local.GetValueOrDefault(Stat.MainHandTriggerGhostCannonsOnAttack) != 0
                || row == PlayerInventories.Offhand1 && local.GetValueOrDefault(Stat.OffHandTriggerGhostCannonsOnAttack) != 0
                || local.GetValueOrDefault(Stat.LocalDisplayGrantsLevelXGhostCannons) > 0;
            if (!triggers) return;
            if (ItemsOf(player).Items(row).FirstOrDefault() is { } host && !IsInactive(player, host.Id))
            {
                matchingHost = host.Id;
                matchingWeapon = swinging;
            }
        }
    }

    // S-442 (BarnacleSnap / Savage Barnacle): creates a shield-scaled periodic snapping barnacle on off-hand hit/kill.
    public static bool TryCreateBarnacleOnOffhandEventLocked(Player player, SpawnedMonster target,
        int sourceEffect, bool offhandAttack, bool killingBlow, double now, Random random)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !offhandAttack
            || !target.Hostile || target.Invulnerable)
            return false;

        var skills = SkillsFor(player);
        if (sourceEffect >= 0 && skills.EffectId(sourceEffect) == BarnacleSnapEffect)
            return false; // this_skill_cannot_create_barnacles

        if (ItemsOf(player).Items(PlayerInventories.Offhand1).FirstOrDefault() is not { } offhand
            || IsInactive(player, offhand.Id))
            return false;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { } grant && grant.Host == offhand.Id && grant.EffectId == BarnacleSnapEffect);
        if (source is null) return false;

        var gem = SupportedSkill(player, source.Id);
        if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return false;

        bool rareOrUnique = target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        int chance = 0;
        if (killingBlow)
            chance = Math.Max(chance, gem.Stats.GetValueOrDefault(Stat.CreateBarnacleOnKillingBlowWithOffhandPctChance, 25));
        if (rareOrUnique)
            chance = Math.Max(chance, gem.Stats.GetValueOrDefault(Stat.CreateBarnacleOnOffhandHitVsRareUniquePctChance, 25));
        if (chance <= 0 || (chance < 100 && random.Next(100) >= chance))
            return false;

        var playerStats = CharacterPlayerStats(player);
        int cap = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.MaximumBarnacleCountAllowed, BarnacleSnapBaseCap), 1, 10);
        int durMs = gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, BarnacleSnapBaseDurationMs);
        double duration = Math.Max(0.5, SkillDurationModifiers.Seconds(
            durMs > 0 ? durMs : BarnacleSnapBaseDurationMs,
            k => playerStats.GetValueOrDefault(k), k => gem.Stats.GetValueOrDefault(k),
            DurationKinds(player, gem.Effect)));
        int rateMs = gem.Stats.GetValueOrDefault(Stat.BarnacleSnapBaseActivateRateMs, BarnacleSnapBaseRateMs);
        double speedFactor = Math.Max(0.2, 1 + playerStats.GetValueOrDefault(Stat.AttackSpeedPlusPct) / 100.0);
        double interval = Math.Max(0.15, (rateMs > 0 ? rateMs : BarnacleSnapBaseRateMs) / 1000.0 / speedFactor);
        int baseRadius = gem.Stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, BarnacleSnapBaseRadius);
        int radius = SkillRadius(player, baseRadius > 0 ? baseRadius : BarnacleSnapBaseRadius, gem.Stats, spell: false, gem.Effect, playerStats);

        if (!BarnacleStates.TryGetValue(player, out var state) || state.Epoch != player.ProjectileEpoch)
        {
            state = new BarnacleState(player.ProjectileEpoch);
            BarnacleStates.AddOrUpdate(player, state);
        }

        state.Active.RemoveAll(b => b.ExpiresAt <= now);
        while (state.Active.Count >= cap) state.Active.RemoveAt(0);
        state.Active.Add(new ActiveBarnacle
        {
            At = target.Walk.Position(now),
            ExpiresAt = now + duration,
            NextSnapAt = now,
            Interval = interval,
            Radius = radius,
            SkillId = source.Id,
            Gem = gem,
            Epoch = player.ProjectileEpoch,
        });
        return true;
    }

    /// <summary>Computes Savage Barnacle's physical damage packet scaled by the equipped shield's Armour + Evasion.</summary>
    public static DamagePacket BarnacleSnapDamagePacket(Player player, SupportedGem gem)
    {
        int Own(uint k) => gem.Stats.GetValueOrDefault(k);
        var shield = ActiveShieldDefences(player);
        long per15 = shield is { } s ? (long)((s.Armour + s.Evasion) / 15) : 0;
        int min = ActorScale.Saturate(Own(Stat.OffHandLocalMinimumAddedPhysicalDamage)
            + per15 * Own(Stat.OffHandMinimumAddedPhysicalDamagePer15ShieldArmourAndEvasionRating));
        int max = ActorScale.Saturate(Own(Stat.OffHandLocalMaximumAddedPhysicalDamage)
            + per15 * Own(Stat.OffHandMaximumAddedPhysicalDamagePer15ShieldArmourAndEvasionRating));
        if (min <= 0) min = 4;
        if (max < min) max = Math.Max(min, 6);
        var playerStats = CharacterPlayerStats(player);
        double inc = 1 + (playerStats.GetValueOrDefault(Stat.DamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.PhysicalDamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.AttackDamagePlusPct)) / 100.0;
        return DamagePacket.Of(DamageType.Physical, min, max).Scale(Math.Max(0.1, inc));
    }

    internal static void ClearDeepwaterItemSkills(Player player)
    {
        GhostCannonCooldowns.Remove(player);
        BarnacleStates.Remove(player);
    }

    internal static void ClearAllDeepwaterItemSkills()
    {
        foreach (var (player, _) in GhostCannonCooldowns) GhostCannonCooldowns.Remove(player);
        foreach (var (player, _) in BarnacleStates) BarnacleStates.Remove(player);
    }

    public static int TickDeepwaterBarnaclesLocked(Player player, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;
        if (!BarnacleStates.TryGetValue(player, out var state) || state.Epoch != player.ProjectileEpoch || state.Active.Count == 0)
            return 0;

        int snaps = 0;
        var rng = AreaRng(player);
        var playerStats = CharacterPlayerStats(player);
        for (int i = state.Active.Count - 1; i >= 0; i--)
        {
            var barnacle = state.Active[i];
            if (now >= barnacle.ExpiresAt)
            {
                state.Active.RemoveAt(i);
                continue;
            }
            if (now < barnacle.NextSnapAt) continue;
            barnacle.NextSnapAt = now + barnacle.Interval;
            var packet = BarnacleSnapDamagePacket(player, barnacle.Gem);
            var hitMonsters = new List<(uint Id, SpawnedMonster Monster)>();
            foreach (var (id, monster) in player.Area.Monsters)
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.Invulnerable) continue;
                if (Dist(barnacle.At, monster.Walk.Position(now)) <= barnacle.Radius)
                    hitMonsters.Add((id, monster));
            }
            if (hitMonsters.Count == 0) continue;
            snaps++;
            foreach (var (id, monster) in hitMonsters)
            {
                var (damage, _, resisted, takenRules) = ResolveMonsterHit(monster, packet.Roll(rng),
                    critical: false, attack: true, now, HitResistMods(playerStats, barnacle.Gem.Stats),
                    Penetration.Of(playerStats, Stats, false, barnacle.Gem.Stats), false, rng,
                    trapOrMine: false, spell: false);
                int chaos = MonsterHitChaosDamage(monster, resisted, spell: false, now, damage, takenRules);
                if (ApplyTypedMonsterHitLocked(player, monster, damage, chaos, playerStats: playerStats) is { } accepted)
                    CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, BarnacleSnapEffect,
                        playerKill: true, skill: barnacle.Gem.Stats);
            }
        }
        return snaps;
    }
}
