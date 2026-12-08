using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string TriggeredExplosionEffect = "TriggeredExplosion";
    public const string FireBurstOnHitEffect = "FireBurstOnHit";
    public const string IgnitionBlastEffect = "IgnitionBlast";
    public const string BoneNovaEffect = "BoneNova";
    public const string IcicleBurstEffect = "IcicleBurst";
    public const string LightningBoltEffect = "LightningBolt";
    public const string LightningBoltOnHitEffect = "LightningBoltOnHit";
    public const string TriggeredShockedGroundEffect = "TriggeredShockedGround";
    public const string TriggeredShockedGroundOnHitEffect = "TriggeredShockedGroundOnHit";
    public const string ResentmentCindersEffect = "ResentmentUniqueSkill";
    public const string AnimosityTearsEffect = "AnimosityUniqueSkill";
    public const string SolartwineBlindingNovaEffect = "SolartwineBlindingNova";
    public const string BitingBraidNovaEffect = "BitingBraidNova";

    public static bool IsItemElementalTriggerEffect(string? effectId) =>
        effectId is TriggeredExplosionEffect or FireBurstOnHitEffect or IgnitionBlastEffect
            or BoneNovaEffect or IcicleBurstEffect or LightningBoltEffect or LightningBoltOnHitEffect
            or TriggeredShockedGroundEffect or TriggeredShockedGroundOnHitEffect
            or ResentmentCindersEffect or AnimosityTearsEffect
            or SolartwineBlindingNovaEffect or BitingBraidNovaEffect;

    const ushort CindersBuffRow = 1798, CinderflameBuffRow = 239;
    const int MaxCinderflameStacks = 10, CinderflameExposureThreshold = 5;

    sealed class CinderflameStack(double endsAt)
    {
        public double EndsAt { get; } = endsAt;
    }

    sealed class ItemBowDotState
    {
        public readonly List<CinderflameStack> Cinderflame = [];
        public double PhysicalUntil;
    }

    static readonly RuleTable<SpawnedMonster, ItemBowDotState> ItemBowDots = new();

    /// <summary>Number of active Cinderflame and Tears of Rot damage effects on the enemy.</summary>
    public static int ActiveItemBowDotCount(SpawnedMonster monster, double now) =>
        ItemBowDots.TryGetValue(monster, out var state)
            ? state.Cinderflame.Count(s => s.EndsAt > now) + (now < state.PhysicalUntil ? 1 : 0)
            : 0;

    internal static void ReconcileCinders(Player player)
    {
        bool active = CurrentGameRules && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && AllWornGrantedSkillsOf(player).Any(w => w.EffectId == ResentmentCindersEffect
                && !w.Support && !IsInactive(player, w.Host) && LeagueFor(player).Rules.AllowsGemEffect(w.EffectId));
        if (active) player.Area.Buffs.Keep(player.Id, new(CindersBuffRow, player.Id));
        else if (player.Area.Buffs.HasRow(player.Id, CindersBuffRow))
            player.Area.Buffs.Clear(player.Id, CindersBuffRow, player.Id);
    }

    sealed class ItemShockedGroundPatch
    {
        public required ulong SourceId;
        public required (int X, int Y) Centre;
        public required int Radius;
        public required double EndsAt;
        public required int BaseShockPct;
        public required IReadOnlyDictionary<uint, int> PlayerStats;
    }

    static readonly RuleTable<Player, List<ItemShockedGroundPatch>> ItemShockedGrounds = new();
    static long NextItemShockedGroundId = 0x7100_0000;

    /// <summary>Number of active item-triggered Shocked Ground patches belonging to <paramref name="player"/>.</summary>
    public static int ActiveItemShockedGroundCount(Player player, double now)
    {
        if (!ItemShockedGrounds.TryGetValue(player, out var patches)) return 0;
        int count = 0;
        for (int i = 0; i < patches.Count; i++)
            if (now < patches[i].EndsAt) count++;
        return count;
    }

    internal static void ClearItemShockedGrounds(Player player) => ItemShockedGrounds.Remove(player);

    internal static void ClearAllItemShockedGrounds()
    {
        foreach (var (player, _) in ItemShockedGrounds) ItemShockedGrounds.Remove(player);
    }

    static bool HasWornItemElementalOnHit(Player player)
    {
        var worn = AllWornGrantedSkillsOf(player);
        for (int i = 0; i < worn.Count; i++)
            if (worn[i].EffectId is FireBurstOnHitEffect or BoneNovaEffect or IcicleBurstEffect
                or LightningBoltEffect or TriggeredShockedGroundOnHitEffect or TriggeredStarfallEffect
                or ResentmentCindersEffect or AnimosityTearsEffect)
                return true;
        return false;
    }

    static bool HasWornItemElementalWhenHit(Player player)
    {
        var worn = AllWornGrantedSkillsOf(player);
        for (int i = 0; i < worn.Count; i++)
            if (worn[i].EffectId is TriggeredShockedGroundEffect or SolartwineBlindingNovaEffect or BitingBraidNovaEffect)
                return true;
        return false;
    }

    static bool HasWornItemElementalOnKill(Player player)
    {
        var worn = AllWornGrantedSkillsOf(player);
        for (int i = 0; i < worn.Count; i++)
            if (worn[i].EffectId is TriggeredExplosionEffect or IgnitionBlastEffect)
                return true;
        return false;
    }

    // S-419 (FireBurstOnHit), S-421 (BoneNova), S-422 (IcicleBurst), S-423 (LightningBolt on crit),
    // S-424 (TriggeredShockedGroundOnHit).
    internal static int TriggerItemElementalOnHitLocked(Player player, SpawnedMonster target, bool attack,
        bool critical, double now, bool melee = false, string? hitWeaponClass = null)
    {
        if (!target.Hostile || target.Invulnerable || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornItemElementalOnHit(player))
            return 0;

        var skills = SkillsFor(player);
        int triggered = 0;
        var hitAt = target.Walk.Position(now);
        bool targetBleeding = target.Bleeds.Burning || target.Bleeds.IgnitedAt(now);
        bool targetFrozen = target.Ailments.FrozenAtDeath(now);
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;

            if (effectId == FireBurstOnHitEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastOnHitPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, hitAt, now,
                        extraFireFlat: 0, baseRadius: 22))
                    triggered++;
            }
            else if (effectId == BoneNovaEffect)
            {
                if (!attack || !targetBleeding) continue;
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerOnHittingBleedingEnemyPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                if (ExecuteItemAttackNovaLocked(player, source.Id, gem, effectId, target.ObjectId, hitAt, now))
                    triggered++;
            }
            else if (effectId == IcicleBurstEffect)
            {
                if (!targetFrozen) continue;
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.TriggerOnHitVsFrozenEnemyPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                if (ExecuteItemAttackNovaLocked(player, source.Id, gem, effectId, target.ObjectId, hitAt, now))
                    triggered++;
            }
            else if (effectId == LightningBoltEffect)
            {
                if (!critical) continue;
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastOnCritPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, hitAt, now,
                        extraFireFlat: 0, baseRadius: 18))
                    triggered++;
            }
            else if (effectId == TriggeredShockedGroundOnHitEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastOnHitPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                if (SpawnItemShockedGroundLocked(player, source.Id, gem, effectId, hitAt, now))
                    triggered++;
            }
            else if (effectId == TriggeredStarfallEffect)
            {
                if (!attack || !melee || !critical) continue;
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerOnMeleeCriticalHitPct, 100);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                if (ExecuteItemAttackNovaLocked(player, source.Id, gem, effectId, originTargetId: 0, hitAt, now))
                    triggered++;
            }
            else if (effectId is ResentmentCindersEffect or AnimosityTearsEffect)
            {
                if (!attack || melee || (hitWeaponClass ?? WeaponFor(player).ItemClass) != "Bow") continue;
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                if (ExecuteItemBowDotLocked(player, source.Id, gem, effectId, target, now))
                    triggered++;
            }
        }
        return triggered;
    }

    // S-424 (TriggeredShockedGround) & S-440 (Blazing Glare / Caustic Retribution when hit).
    internal static int TriggerItemElementalWhenHitLocked(Player player, double now, uint attacker)
    {
        if (attacker == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornItemElementalWhenHit(player))
            return 0;

        var skills = SkillsFor(player);
        int triggered = 0;
        var centre = player.Walk.Position(now);
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId == TriggeredShockedGroundEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) continue;
                if (SpawnItemShockedGroundLocked(player, source.Id, gem, TriggeredShockedGroundEffect, centre, now))
                    triggered++;
            }
            else if (effectId is SolartwineBlindingNovaEffect or BitingBraidNovaEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                int chance = gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct, 100);
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) continue;
                int level = Math.Max(1, player.Pools.Level);
                if (effectId == SolartwineBlindingNovaEffect)
                {
                    int minF = gem.Stats.GetValueOrDefault(Stat.MinimumAddedFireDamagePerLevel, 15) * level;
                    int maxF = gem.Stats.GetValueOrDefault(Stat.MaximumAddedFireDamagePerLevel, 26) * level;
                    if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, centre, now,
                            extraFireFlat: 0, baseRadius: 30, extraFireMin: minF, extraFireMax: maxF, blindOnHit: true))
                        triggered++;
                }
                else
                {
                    int minC = gem.Stats.GetValueOrDefault(Stat.MinimumAddedChaosDamagePerLevel, 11) * level;
                    int maxC = gem.Stats.GetValueOrDefault(Stat.MaximumAddedChaosDamagePerLevel, 19) * level;
                    if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, centre, now,
                            extraFireFlat: 0, baseRadius: 30, extraChaosMin: minC, extraChaosMax: maxC))
                        triggered++;
                }
            }
        }
        return triggered;
    }

    // S-416 (TriggeredExplosion: Fire Burst on kill) & S-420 (IgnitionBlast: ignited enemy death explosion).
    internal static void QueueItemElementalOnKillLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!victim.Hostile || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornItemElementalOnKill(player))
            return;

        double killedAt = AreaTime(player);
        bool victimIgnited = victim.Ignites.Burning || victim.Ignites.DiedBurning || victim.Ignites.IgnitedAt(killedAt);
        long victimMaxLife = Math.Max(0, victim.MaxLife);

        var skills = SkillsFor(player);
        List<(ushort Id, int Effect, string EffectId)>? matches = null;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId != TriggeredExplosionEffect && (effectId != IgnitionBlastEffect || !victimIgnited))
                continue;
            (matches ??= []).Add((source.Id, source.Effect, effectId));
        }
        if (matches is null) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
                return;
            double now = AreaTime(player);
            foreach (var (id, effect, effectId) in matches)
            {
                var gem = SupportedSkill(player, id);
                if (gem.Effect != effect || GemSkillInstanceDisabled(player, gem.Effect, id, triggered: true) is not null)
                    continue;
                if (effectId == TriggeredExplosionEffect)
                {
                    int chance = gem.Stats.GetValueOrDefault(Stat.ChanceToCastOnKillPctTargetSelf, 100);
                    if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                    ExecuteItemSpellBurstLocked(player, id, gem, effectId, at, now, extraFireFlat: 0, baseRadius: 20);
                }
                else if (effectId == IgnitionBlastEffect)
                {
                    int lifePct = gem.Stats.GetValueOrDefault(Stat.IgnitionBlastPctMaxLifeAsFireOnDeath);
                    int extraFire = lifePct > 0
                        ? (int)Math.Clamp(victimMaxLife * lifePct / 100L, 0L, int.MaxValue) : 0;
                    ExecuteItemSpellBurstLocked(player, id, gem, effectId, at, now, extraFireFlat: extraFire, baseRadius: 22);
                }
            }
        });
    }

    static bool ExecuteItemSpellBurstLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        (int X, int Y) centre, double now, int extraFireFlat, int baseRadius,
        int extraPhysicalMin = 0, int extraPhysicalMax = 0,
        int extraFireMin = 0, int extraFireMax = 0,
        int extraChaosMin = 0, int extraChaosMax = 0,
        bool blindOnHit = false)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);

        var basePacket = DamagePacket.Empty;
        void AddSpell(DamageType type, uint minStat, uint maxStat)
        {
            int min = gem.Stats.GetValueOrDefault(minStat);
            int max = gem.Stats.GetValueOrDefault(maxStat);
            if (max > 0) basePacket = basePacket.Add(type, new(min, max));
        }
        AddSpell(DamageType.Physical, Stat.SpellMinimumBasePhysicalDamage, Stat.SpellMaximumBasePhysicalDamage);
        AddSpell(DamageType.Fire, Stat.SpellMinimumBaseFireDamage, Stat.SpellMaximumBaseFireDamage);
        AddSpell(DamageType.Cold, Stat.SpellMinimumBaseColdDamage, Stat.SpellMaximumBaseColdDamage);
        AddSpell(DamageType.Lightning, Stat.SpellMinimumBaseLightningDamage, Stat.SpellMaximumBaseLightningDamage);
        AddSpell(DamageType.Chaos, Stat.SpellMinimumBaseChaosDamage, Stat.SpellMaximumBaseChaosDamage);
        if (extraFireFlat > 0)
            basePacket = basePacket.Add(DamageType.Fire, new(extraFireFlat, extraFireFlat));
        if (extraPhysicalMax > 0)
            basePacket = basePacket.Add(DamageType.Physical, new(extraPhysicalMin, extraPhysicalMax));
        if (extraFireMax > 0)
            basePacket = basePacket.Add(DamageType.Fire, new(extraFireMin, extraFireMax));
        if (extraChaosMax > 0)
            basePacket = basePacket.Add(DamageType.Chaos, new(extraChaosMin, extraChaosMax));

        if (!basePacket.IsZero)
        {
            int radius = SkillRadius(player, baseRadius, gem.Stats, spell: true, gem.Effect, playerStats);
            var conversion = DamageStats.Conversion(combined, Stats, attack: null);
            var modifiers = gem.Supports.SelectMany(s => s.Stats)
                .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
                .Select(s => (s.Key, s.Value)).ToList();
            var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
            var packet = PlayerHitDamage.Resolve(basePacket, Get, conversion,
                spell: true, area: true, projectile: false, supportModifiers: modifiers, skillTypes: types);
            if (!packet.IsZero)
            {
                var rng = AreaRng(player);
                var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: true,
                    elementalSkill: IsElementalSkill(player, gem.Effect), area: true);
                var mods = HitResistMods(playerStats, gem.Stats);
                var penetration = Penetration.Of(playerStats, Stats, true, gem.Stats);
                var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
                int critChance = SkillsFor(player).SpellCritChance(gem.Effect, gem.Level) ?? 0;
                int baseCritMult = SupportedCriticalMultiplier(player, gem, null, playerStats);

                foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
                {
                    if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                        || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                        || !MonsterPresent(player, id, monster))
                        continue;
                    bool critical = critChance > 0
                        && RollCriticalStrike(player, critChance, gem.Stats, attack: false, criticalRoll, playerStats);
                    var (damage, _, resisted, takenRules) = ResolveMonsterHit(monster,
                        hitRolls.RollBeforeDamageMultiplier(packet, rng, critical), critical: critical, attack: false, now, mods,
                        PenetrationAgainst(player, id, now, penetration),
                        hitRolls.InvertsResistance(rng), rng, trapOrMine: false, spell: true);
                    if (critical)
                        damage = DamageModel.CriticalDamage(damage, CriticalMultiplierOn(monster, baseCritMult, now, playerStats, gem.Stats));
                    int chaos = MonsterHitChaosDamage(monster, resisted, spell: true, now, damage, takenRules);
                    if (ApplyTypedMonsterHitLocked(player, monster, damage, chaos, playerStats: playerStats) is not { } accepted)
                        continue;
                    if (accepted.StageStarts)
                    {
                        CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                        accepted = accepted with { StageStarts = false };
                    }
                    if (blindOnHit)
                        InflictMonsterBlind(player, id, monster, now,
                            (100, Get(Stat.BlindEffectPlusPct), BlindSeconds(Get)), rng);
                    CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, effectId, playerKill: true, skill: gem.Stats);
                }
            }
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {effectId} triggered"));
        return true;
    }

    static bool ExecuteItemAttackNovaLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        uint originTargetId, (int X, int Y) centre, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        var coefficients = SkillsFor(player).DamageCoefficients(gem.Effect, gem.Level);
        double mult = coefficients.Base > 0 ? coefficients.Base / 10000d : 1d;
        var basePacket = WeaponFor(player).HitDamage(playerStats).Scale(mult);

        if (!basePacket.IsZero)
        {
            var conversion = DamageStats.Conversion(combined, Stats, attack: true);
            var modifiers = gem.Supports.SelectMany(s => s.Stats)
                .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
                .Select(s => (s.Key, s.Value)).ToList();
            var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
            var packet = PlayerHitDamage.Resolve(basePacket, Get, conversion,
                spell: false, area: false, projectile: true, supportModifiers: modifiers, skillTypes: types);
            if (!packet.IsZero)
            {
                int projCount = Math.Clamp(1 + combined.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 24);
                const double range = 55;
                const double rayWidth = 6;
                var rng = AreaRng(player);
                var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: false,
                    elementalSkill: IsElementalSkill(player, gem.Effect));
                var mods = HitResistMods(playerStats, gem.Stats);
                var penetration = Penetration.Of(playerStats, Stats, false, gem.Stats);
                var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
                int critChance = Math.Max(0, playerStats.GetValueOrDefault(Stat.MainHandCriticalStrikeChance, 500));
                int baseCritMult = SupportedCriticalMultiplier(player, gem, WeaponFor(player), playerStats);

                var nearby = player.Area.MonstersNear(centre, (int)range).ToArray();
                var hitSet = new HashSet<uint>();
                for (int p = 0; p < projCount; p++)
                {
                    double angle = Math.Tau * p / projCount;
                    double rx = Math.Cos(angle), ry = Math.Sin(angle);
                    uint bestId = 0;
                    SpawnedMonster? bestMonster = null;
                    double bestDist = double.MaxValue;
                    for (int i = 0; i < nearby.Length; i++)
                    {
                        var (id, m) = nearby[i];
                        if (id == originTargetId || hitSet.Contains(id)
                            || m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                            || MonsterAsleep(player, id) || !MonsterPresent(player, id, m))
                            continue;
                        var pos = m.Walk.Position(now);
                        double dx = pos.X - centre.X, dy = pos.Y - centre.Y;
                        double along = dx * rx + dy * ry;
                        if (along < 0 || along > range) continue;
                        double perp = Math.Abs(dx * ry - dy * rx);
                        if (perp <= rayWidth + 4 && along < bestDist)
                        {
                            bestDist = along;
                            bestId = id;
                            bestMonster = m;
                        }
                    }
                    if (bestMonster is null) continue;
                    hitSet.Add(bestId);
                    bool critical = RollCriticalStrike(player, critChance, gem.Stats, attack: true, criticalRoll, playerStats);
                    var (damage, _, resisted, takenRules) = ResolveMonsterHit(bestMonster,
                        hitRolls.RollBeforeDamageMultiplier(packet, rng, critical), critical: critical, attack: true, now, mods,
                        PenetrationAgainst(player, bestId, now, penetration),
                        hitRolls.InvertsResistance(rng), rng, trapOrMine: false, spell: false);
                    if (critical)
                        damage = DamageModel.CriticalDamage(damage, CriticalMultiplierOn(bestMonster, baseCritMult, now, playerStats, gem.Stats));
                    int chaos = MonsterHitChaosDamage(bestMonster, resisted, spell: false, now, damage, takenRules);
                    if (ApplyTypedMonsterHitLocked(player, bestMonster, damage, chaos, playerStats: playerStats) is not { } accepted)
                        continue;
                    if (accepted.StageStarts)
                    {
                        CommitProjectileBossStage(session, bestId, bestMonster, session.Runtime.Now);
                        accepted = accepted with { StageStarts = false };
                    }
                    CommitAcceptedHitLocked(player, bestId, bestMonster, accepted, damage, now, effectId, playerKill: true, skill: gem.Stats);
                }
            }
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {effectId} triggered"));
        return true;
    }

    static bool SpawnItemShockedGroundLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        (int X, int Y) centre, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(
            gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 5000),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return false;
        int radius = SkillRadius(player, 18, gem.Stats, spell: true, gem.Effect, playerStats);
        int baseShock = gem.Stats.GetValueOrDefault(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var mag ? mag : 15;

        var patch = new ItemShockedGroundPatch
        {
            SourceId = (ulong)Interlocked.Increment(ref NextItemShockedGroundId),
            Centre = centre,
            Radius = radius,
            EndsAt = now + duration,
            BaseShockPct = baseShock,
            PlayerStats = playerStats,
        };
        var list = ItemShockedGrounds.GetOrCreateValue(player);
        list.RemoveAll(p => now >= p.EndsAt);
        list.Add(patch);

        if (GroundKindOf("Lightning") is { Art.Length: > 0 } kind)
        {
            uint id = player.TakeObjectId();
            player.TrackProjectileObject(id);
            float scale = kind.ArtCells > 0 ? (float)(radius / kind.ArtCells) : 1f;
            var groundObj = new GroundEffectObject(centre.X, centre.Y, kind.ArtRow, kind.Art, (float)duration)
            {
                Scale = scale,
                Team = 0,
            };
            int objEpoch = player.ProjectileEpoch;
            session.Enqueue(() => SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), groundObj.Blob()),
                $"0x02bb {effectId} shocked ground",
                still: () => CurrentGameWork && player.ProjectileActive(objEpoch) && !player.Closed && !player.LeavingArea));
            AfterSeconds(player, duration + 0.05, () =>
            {
                player.UntrackProjectileObject(id);
                if (CurrentGameWork && player.ProjectileActive(objEpoch) && !player.Closed && !player.LeavingArea)
                    _ = SendWorldRemoval(player, id, $"0x02bd {effectId} shocked ground end");
            });
        }

        ApplyItemShockedGroundPulseLocked(player, patch, now);
        ScheduleItemShockedGroundTick(player, patch, player.ProjectileEpoch);

        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {effectId} triggered"));
        return true;
    }

    static void ApplyItemShockedGroundPulseLocked(Player player, ItemShockedGroundPatch patch, double now)
    {
        double remaining = Math.Min(0.65, patch.EndsAt - now);
        if (remaining <= 0) return;
        int AttackerStat(uint stat) => patch.PlayerStats.GetValueOrDefault(stat);
        foreach (var (id, monster) in player.Area.MonstersNear(patch.Centre, patch.Radius))
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, Invulnerable: false }
                || Dist(monster.Walk.Position(now), patch.Centre) > patch.Radius)
                continue;
            monster.Ailments.ApplyAura(MonsterElementalAilments.Kind.Shock, patch.SourceId, remaining, now,
                AttackerStat, n => monster.Effects[n], stated: patch.BaseShockPct);
        }
    }

    static void ScheduleItemShockedGroundTick(Player player, ItemShockedGroundPatch patch, int epoch)
    {
        AfterSeconds(player, 0.5, () =>
        {
            if (!CurrentGameWork || !player.ProjectileActive(epoch) || player.Closed || player.LeavingArea)
                return;
            double now = AreaTime(player);
            if (now >= patch.EndsAt)
            {
                if (ItemShockedGrounds.TryGetValue(player, out var list))
                    list.Remove(patch);
                return;
            }
            ApplyItemShockedGroundPulseLocked(player, patch, now);
            ScheduleItemShockedGroundTick(player, patch, epoch);
        });
    }

    static bool ExecuteItemBowDotLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        SpawnedMonster target, double now)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return false;

        bool isFire = effectId == ResentmentCindersEffect;
        // Cinders is activated when the bow is equipped. Each subsequent bow hit applies a debuff stack.
        if (!isFire && CooldownForSkill(player, skillId) is { } cooldown)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }
        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(
            gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return false;

        int perMin = isFire
            ? gem.Stats.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute, 20000)
            : gem.Stats.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute, 37500);
        double dps = perMin / 60d;
        var dotState = ItemBowDots.GetOrCreateValue(target);
        double endsAt = now + duration;
        CinderflameStack? cinderflame = null;
        if (isFire)
        {
            var stacks = dotState.Cinderflame;
            stacks.RemoveAll(s => s.EndsAt <= now);
            if (stacks.Count >= CinderflameExposureThreshold
                && playerStats.GetValueOrDefault(Stat.FireExposureOnHitMagnitudeVsMaxStacksResentmentDebuff) is < 0 and var baseExposure
                && InflictedExposure(playerStats.GetValueOrDefault, DamageType.Fire, baseExposure) is < 0 and var exposure)
                Expose(target, Array.IndexOf(ExposureTypes, DamageType.Fire), exposure, now);
            if (stacks.Count >= MaxCinderflameStacks)
                stacks.RemoveAt(0);
            cinderflame = new(endsAt);
            stacks.Add(cinderflame);
            PresentCinderflame(player, target, dotState, now);
        }
        else dotState.PhysicalUntil = Math.Max(dotState.PhysicalUntil, endsAt);

        var type = isFire ? DamageType.Fire : DamageType.Physical;
        uint targetId = target.ObjectId;
        int epoch = player.ProjectileEpoch;
        const double tickStep = 0.25;
        if (cinderflame is not null)
        {
            // Arm one tick at a time so cancelled/replaced stacks cannot leave a full chain of queued damage.
            QueueTick(0, Math.Min(tickStep, duration));
            return true;
        }

        int ticks = Math.Clamp((int)Math.Ceiling(duration / tickStep), 1, 24);
        for (int t = 1; t <= ticks; t++)
            QueueTick((t - 1) * tickStep, t * tickStep);

        void QueueTick(double previous, double offset)
        {
            double delay = cinderflame is null || previous == 0 ? offset : offset - (AreaTime(player) - now);
            AfterAsPlayer(player, delay, async p =>
            {
                bool killed = false;
                using (ProjectileMutation(p, advance: false))
                {
                    if (!CurrentGameWork || !p.ProjectileActive(epoch) || p.Closed || p.LeavingArea
                        || target.Dead || target.Life == 0
                        || !p.Area.Monsters.TryGetValue(targetId, out var live) || !ReferenceEquals(live, target)
                        || cinderflame is not null && !dotState.Cinderflame.Contains(cinderflame))
                        return;
                    double tickNow = AreaTime(p);
                    if (!target.Invulnerable)
                    {
                        double raw = dps * (offset - previous) * MonsterDotTaken(target, type, tickNow);
                        int dmg = Math.Max(1, (int)Math.Round(raw));
                        int lifeDmg = ApplyMonsterDotEnergyShieldLocked(p.Area, target, dmg, chaos: false, tickNow);
                        bool stageStarts = false;
                        if (lifeDmg > 0) (target.Life, stageStarts) = TakeOwnerDamageLocked(p, target, lifeDmg);
                        target.Aggro = target.Life > 0;
                        if (target.Life == 0)
                        {
                            target.Dead = true;
                            CleanupDeadMonsterLocked(p.Area, targetId, target);
                            CollectVaalSoulAtDeathLocked(p, target);
                            killed = true;
                        }
                        if (stageStarts) CommitBossStage(p, targetId, target, tickNow);
                    }
                    if (cinderflame is not null)
                    {
                        if (offset < duration && !killed) QueueTick(offset, Math.Min(offset + tickStep, duration));
                        else if (dotState.Cinderflame.Remove(cinderflame) && !killed)
                            PresentCinderflame(p, target, dotState, tickNow);
                    }
                }
                if (killed)
                {
                    SetStats(p, targetId, [(Stat.HideMiniLifeBar, 1)]);
                    await MonsterKilled(p, targetId, target, byHit: false);
                }
            });
        }

        var hitAt = target.Walk.Position(now);
        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {effectId} triggered"));
        return true;
    }

    static void PresentCinderflame(Player player, SpawnedMonster target, ItemBowDotState state, double now)
    {
        var active = state.Cinderflame.Where(s => s.EndsAt > now).ToArray();
        if (active.Length == 0)
            player.Area.Buffs.Clear(target.ObjectId, CinderflameBuffRow, target.ObjectId);
        else
            player.Area.Buffs.Set(target.ObjectId, new(CinderflameBuffRow, target.ObjectId,
                U68: Buff.Seconds(active.Max(s => s.EndsAt) - now), Stacks: (ushort)active.Length));
    }
}
