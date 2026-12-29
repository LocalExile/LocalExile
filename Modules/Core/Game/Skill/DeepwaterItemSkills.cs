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
    const int BarnacleSnapBaseRadius = 18;
    const int BarnacleSnapBaseRateMs = 800;
    const int BarnacleSnapBaseDurationMs = 5_000;
    const int BarnacleSnapBaseCap = 3;

    sealed class GhostCannonCooldown
    {
        public int Epoch;
        public SingleUseCooldownState? Use;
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

    static int GhostCannonSplitCount(ProjectileProfile volley) =>
        volley.CannotSplit ? 0 : Math.Min(volley.Split, ProjectileLimits.Count);

    // Each additional projectile creates a cannon. Each cannon still fires a single shot.
    static int GhostCannonCount(int basis, int projectiles)
    {
        if (basis <= 0) basis = GhostCannonsBaseCount;
        return (int)Math.Clamp((long)basis + projectiles - 1, 1, 24);
    }

    // S-438 (GhostCannons / Ghostly Artillery): fires a parallel row of fire-converted cannon projectiles on weapon attack.
    public static int TriggerGhostCannonsOnAttackLocked(Player player, AttackHand hand,
        SkillCatalog.Unarmed weapon, SkillCatalog.Unarmed? secondWeapon, (int X, int Y) aim, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        var session = ProjectilesFor(player);
        if (!session.Active) return 0;

        uint matchingHost = 0;
        AttackHand matchingHand = AttackHand.Main;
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
        var playerStats = CharacterPlayerStats(player);
        var cooldown = CooldownPlan(player, gem, playerStats)
            ?? new SingleUseCooldown(GhostCannonsCooldownMs, playerStats.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct));
        var cd = GhostCannonCooldowns.GetOrCreateValue(player);
        if (cd.Epoch != player.ProjectileEpoch || cd.Use is null)
        {
            cd.Epoch = player.ProjectileEpoch;
            cd.Use = new(now, cooldown.RecoveryRate);
        }
        if (!cd.Use.TryUse(now, cooldown with { Uses = 1 })) return 0;

        var origin = player.Walk.Position(now);
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double fx = len > 0.01 ? dx / len : 1.0;
        double fy = len > 0.01 ? dy / len : 0.0;
        double px = -fy, py = fx;

        int span = gem.Stats.GetValueOrDefault(Stat.ActiveSkillAdditionalProjectilesFireParallelXDist);
        double width = span > 0 ? span : GhostCannonsParallelSpan;
        var stats = MergeSkillStats(playerStats, gem.Stats);
        var volley = GatewayProjectileDefaults.Resolve(GhostCannonsEffect, stats.GetValueOrDefault, 1, attack: true);
        int basis = stats.GetValueOrDefault(Stat.TriggeredGhostCannonsBaseNumberOfCannonsToFire);
        int count = GhostCannonCount(basis, volley.Count);
        if (stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire) <= 0)
            stats[Stat.SkillPhysicalDamagePctToConvertToFire] = 50;

        var coefficients = skills.DamageCoefficients(gem.Effect, gem.Level);
        var basePacket = SupportedAttackDamage.Raw(matchingWeapon, stats.GetValueOrDefault, new(0),
            coefficients.Base, coefficients.Added, melee: false);
        var supportTypes = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        var supportStats = gem.Supports.SelectMany(support => support.Stats).Select(stat => (stat.Key, stat.Value)).ToArray();
        var packet = PlayerHitDamage.Resolve(basePacket, stats.GetValueOrDefault,
            DamageStats.Conversion(stats, Stats, attack: true), spell: false, area: true, projectile: true,
            supportModifiers: supportStats, skillTypes: supportTypes,
            wieldingWand: matchingWeapon.WieldingWand, wieldingBow: matchingWeapon.Bow);

        double range = 90.0;
        var emitter = new ProjectileActorKey(player.Id, 0);
        var meta = skills.Projectile("Metadata/Projectiles/GhostProjectile");
        var profile = new ProjectileProfile(meta?.Id ?? "Metadata/Projectiles/GhostProjectile")
        {
            Count = 1,
            Pierce = volley.Pierce,
            Split = GhostCannonSplitCount(volley),
            CannotSplit = volley.CannotSplit,
            SplitRange = volley.SplitRange,
            SplitOnTerrain = volley.SplitOnTerrain,
            SplitAtEndOfRange = volley.SplitAtEndOfRange,
            Speed = ProjectileSpeed.CellsPerSecond(meta?.Speed ?? 2200, _ => 0, _ => 0),
            Range = range,
        };

        var accuracy = SupportedAccuracy(player, source.Id, matchingHand);
        int? weaponCritical = matchingHand == AttackHand.Off ? HandWeaponCritical(player, matchingHand, playerStats) : null;
        int criticalChance = SupportedCriticalChanceFor(player, source.Id, release: true, weaponCritical: weaponCritical);
        var criticalRoll = CaptureSkillCriticalRoll(player, source.Id);
        var leech = HitLeechSources(playerStats, attack: true, gem.Stats, matchingWeapon.LocalSources);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        string ailmentHand = matchingHand == AttackHand.Off ? "off_hand" : "main_hand";
        var ailmentContext = new AilmentPanelStats.Context(ailmentHand, Spell: false)
            { WeaponStats = matchingWeapon.LocalSources };
        var conversion = DamageStats.Conversion(stats, Stats, attack: true);
        var ignite = WithIgniteSpread(IgniteWithTargetCondition(
                AilmentPanelStats.Ignite(ailmentContext, basePacket, conversion, Get, additionalIncreased: 0),
                ailmentContext, basePacket, conversion, Get, Get, 0, player: player),
            playerStats, gem.Stats, spell: false, ailmentHand);
        int fired = 0;
        for (int i = 0; i < count; i++)
        {
            double frac = count == 1 ? 0.0 : (double)i / (count - 1) - 0.5;
            double offset = frac * width;
            int sx = (int)Math.Round(origin.X + px * offset);
            int sy = (int)Math.Round(origin.Y + py * offset);
            int tx = (int)Math.Round(sx + fx * range);
            int ty = (int)Math.Round(sy + fy * range);
            double delay = i * 0.03;

            session.Schedule(ProjectileRuntime.Time(now + delay), () => CurrentGameWork && session.Active, () =>
                new ProjectileUse(profile, new(player.Id, player.ProjectileEpoch), emitter, 1, new(sx, sy), new(tx, ty))
                {
                    EnemyContactsFrom = stats.GetValueOrDefault(Stat.CloseRangeEnemiesAvoidYourProjectiles) != 0
                        ? TargetAccuracy.CloseRangeCells : 0,
                    Payload = new ProjectileOffense(packet, false, accuracy.Rating, criticalChance, 150, GhostCannonsEffect)
                    {
                        Effect = gem.Effect,
                        Level = gem.Level,
                        SourceSkill = source.Id,
                        WeaponAttack = false,
                        AccuracyProfile = accuracy,
                        CriticalRoll = criticalRoll,
                        SkillStats = gem.Stats,
                        Leech = leech,
                        Ignite = ignite,
                    },
                });
            fired++;
        }

        return fired;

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
                matchingHand = row == PlayerInventories.Offhand1 ? AttackHand.Off : AttackHand.Main;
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
        double attackSpeed = (double)playerStats.GetValueOrDefault(Stat.AttackSpeedPlusPct)
            + gem.Stats.GetValueOrDefault(Stat.AttackSpeedPlusPct);
        double speedFactor = Math.Max(0.2, 1 + attackSpeed / 100.0);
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
        var playerStats = CharacterPlayerStats(player);
        double inc = 1 + (playerStats.GetValueOrDefault(Stat.DamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.PhysicalDamagePlusPct)
            + playerStats.GetValueOrDefault(Stat.AttackDamagePlusPct)) / 100.0;
        var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        var modifiers = gem.Supports.SelectMany(support => support.Stats).Select(stat => (stat.Key, stat.Value));
        var (general, typed) = GemSupportDamage.Multipliers(DamageTypeHistory.Physical, modifiers, types);
        int technique = playerStats.GetValueOrDefault(Stat.KeystonePreciseTechnique);
        double more = technique == 0 ? 1 : PlayerHitDamage.PreciseTechniqueMore(technique,
            WeaponAccuracyFor(player, null, playerStats, gem.Stats, gem.Effect), player.Pools.Life);
        var raw = BarnacleSnapBasePacket(player, gem).Scale(Math.Max(0.1, inc) * general * typed * more);
        var conversion = DamageStats.Conversion(MergeSkillStats(playerStats, gem.Stats), Stats, attack: true);
        // The item hit roll applies no less damage of its own, so it goes on the packet, as for other triggered hits.
        return conversion.Apply(raw).Scale(HitRollsFor(playerStats).DamageFactor);
    }

    static DamagePacket BarnacleSnapBasePacket(Player player, SupportedGem gem)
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
        return DamagePacket.Of(DamageType.Physical, min, max);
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
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;
        if (!BarnacleStates.TryGetValue(player, out var quick) || quick.Epoch != player.ProjectileEpoch || quick.Active.Count == 0)
            return 0;
        using var mutation = ProjectileMutation(player, advance: false);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;
        if (!BarnacleStates.TryGetValue(player, out var state) || state.Epoch != player.ProjectileEpoch || state.Active.Count == 0)
            return 0;

        int snaps = 0;
        var rng = AreaRng(player);
        var playerStats = PlayerStatValues(player);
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
            foreach (var (id, monster) in player.Area.MonstersNear(barnacle.At, barnacle.Radius, now))
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.Invulnerable || monster.NonTargetable) continue;
                if (Dist(barnacle.At, monster.Walk.Position(now)) <= barnacle.Radius)
                    hitMonsters.Add((id, monster));
            }
            if (hitMonsters.Count == 0) continue;
            snaps++;
            var own = barnacle.Gem.Stats;
            var combined = MergeSkillStats(playerStats, own);
            int Get(uint stat) => combined.GetValueOrDefault(stat);
            var conversion = DamageStats.Conversion(combined, Stats, attack: true);
            var ailmentRows = AilmentPanelStats.Compute(new("off_hand", Spell: false),
                BarnacleSnapBasePacket(player, barnacle.Gem), conversion, Get);
            var poison = PoisonSettingsFrom(ailmentRows, "off_hand", Get, player: player);
            var session = ProjectilesFor(player);
            int critChance = SupportedCriticalChanceFor(player, barnacle.Gem, release: false,
                extraIncrease: 0, weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
            int critMultiplier = SupportedCriticalMultiplier(player, barnacle.Gem, null, playerStats);
            var critRoll = CaptureSkillCriticalRoll(player, barnacle.SkillId);
            var hitRolls = HitRollsFor(playerStats).ForSkill(barnacle.Gem.Stats.GetValueOrDefault, spell: false,
                elementalSkill: IsElementalSkill(player, barnacle.Gem.Effect), area: true);
            var mods = HitResistMods(playerStats, barnacle.Gem.Stats);
            var penetration = Penetration.Of(playerStats, Stats, false, barnacle.Gem.Stats);
            foreach (var (id, monster) in hitMonsters)
            {
                int blockedPct = 0;
                if (MonsterBlocks(monster, rng, spell: false, now: now, skill: barnacle.Gem.Stats,
                    attacker: playerStats, playerId: player.Id))
                {
                    QueueMonsterTempestShieldLocked(player, monster, now);
                    blockedPct = MonsterBlockedDamagePct(monster);
                    if (blockedPct == 0) continue;
                }
                // Rolled before the hit is applied: a stun can give that same hit Culling Strike.
                StunHit stun = default;
                if (ApplyItemHitLocked(player, id, monster, now, playerStats, barnacle.Gem, true, critChance,
                    critMultiplier, critRoll, hitRolls, packet, mods, penetration, rng, out int damage,
                    out bool critical, out var resisted, out _, out _, blockedPct: blockedPct,
                    beforeHit: (cull, amount, parts, crit) =>
                    {
                        stun = ItemSkillStun(player, barnacle.Gem, monster, amount, parts, true, crit, playerStats);
                        return StunCullsLocked(ref stun, cull, monster, playerStats, own, now, rng);
                    }) is not { } accepted)
                    continue;
                if (damage > 0 && !accepted.StageStarts)
                    AcceptedHitPoisonLocked(player, id, monster, accepted, resisted, false, critical, playerStats, own, poison, now, rng);
                if (accepted.StageStarts)
                {
                    CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                    accepted = accepted with { StageStarts = false };
                }
                CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, BarnacleSnapEffect,
                    playerKill: true, skill: barnacle.Gem.Stats, stun: stun);
            }
        }
        return snaps;
    }
}
