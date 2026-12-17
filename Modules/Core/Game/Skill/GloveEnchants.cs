using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string UniqueInfernoOnCritEffect = "UniqueEnchantmentOfInfernoOnCrit";

    static readonly FrozenSet<string> GloveOnHitEffects = new string[]
    {
        "EnchantmentOfFlamesOnHit", "EnchantmentOfFlamesOnHit2", "EnchantmentOfFlamesOnHit3", "EnchantmentOfFlamesOnHit4",
        "EnchantmentOfBladesOnHit", "EnchantmentOfBladesOnHit2", "EnchantmentOfBladesOnHit3", "EnchantmentOfBladesOnHit4",
        "EnchantmentOfForceOnHit", "EnchantmentOfForceOnHit2", "EnchantmentOfForceOnHit3", "EnchantmentOfForceOnHit4",
        "EnchantmentOfTempestOnHit", "EnchantmentOfTempestOnHit2", "EnchantmentOfTempestOnHit3", "EnchantmentOfTempestOnHit4",
        "EnchantmentOfFuryOnHit", "EnchantmentOfFuryOnHit2", "EnchantmentOfFuryOnHit3", "EnchantmentOfFuryOnHit4",
    }.ToFrozenSet(StringComparer.Ordinal);

    static readonly FrozenSet<string> GloveOnKillEffects = new string[]
    {
        "EnchantmentOfFrostOnKill", "EnchantmentOfFrostOnKill2", "EnchantmentOfFrostOnKill3", "EnchantmentOfFrostOnKill4",
        "EnchantmentOfTheGraveOnKill", "EnchantmentOfTheGraveOnKill2", "EnchantmentOfTheGraveOnKill3", "EnchantmentOfTheGraveOnKill4",
        "EnchantmentOfThunderOnKill", "EnchantmentOfThunderOnKill2", "EnchantmentOfThunderOnKill3", "EnchantmentOfThunderOnKill4",
        "EnchantmentOfWarOnKill", "EnchantmentOfWarOnKill2", "EnchantmentOfWarOnKill3", "EnchantmentOfWarOnKill4",
        "EnchantmentOfInfernoOnKill", "EnchantmentOfInfernoOnKill2", "EnchantmentOfInfernoOnKill3", "EnchantmentOfInfernoOnKill4",
    }.ToFrozenSet(StringComparer.Ordinal);

    static readonly FrozenSet<string> GloveWhenHitEffects = new string[]
    {
        "EnchantmentOfReflectionWhenHit", "EnchantmentOfReflectionWhenHit2", "EnchantmentOfReflectionWhenHit3", "EnchantmentOfReflectionWhenHit4",
        "EnchantmentOfLightWhenCrit", "EnchantmentOfLightWhenCrit2", "EnchantmentOfLightWhenCrit3", "EnchantmentOfLightWhenCrit4",
        "EnchantmentOfWinterWhenHit", "EnchantmentOfWinterWhenHit2", "EnchantmentOfWinterWhenHit3", "EnchantmentOfWinterWhenHit4",
        "EnchantmentOfSpiteWhenHit", "EnchantmentOfSpiteWhenHit2", "EnchantmentOfSpiteWhenHit3", "EnchantmentOfSpiteWhenHit4",
        "EnchantmentOfIreWhenHit", "EnchantmentOfIreWhenHit2", "EnchantmentOfIreWhenHit3", "EnchantmentOfIreWhenHit4",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static bool IsGloveEnchantEffect(string? effectId) =>
        effectId is not null
        && (effectId == UniqueInfernoOnCritEffect
            || GloveOnHitEffects.Contains(effectId)
            || GloveOnKillEffects.Contains(effectId)
            || GloveWhenHitEffects.Contains(effectId));

    internal static bool GloveEnchantsOnHitPossible(Player player) =>
        HasWornGloveEnchant(player, GloveOnHitEffects, UniqueInfernoOnCritEffect);

    static bool HasWornGloveEnchant(Player player, FrozenSet<string> family, string? extra = null)
    {
        var worn = AllWornGrantedSkillsOf(player);
        for (int i = 0; i < worn.Count; i++)
        {
            string eid = worn[i].EffectId;
            if (eid == extra || family.Contains(eid)) return true;
        }
        return false;
    }

    // S-407 (20 glove on-hit enchants) & S-410 (Unyielding Flame UniqueEnchantmentOfInfernoOnCrit).
    internal static int TriggerGloveEnchantsOnHitLocked(Player player, SpawnedMonster target, bool attack,
        bool critical, double now)
    {
        if (!target.Hostile || target.Invulnerable || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornGloveEnchant(player, GloveOnHitEffects, UniqueInfernoOnCritEffect))
            return 0;

        var skills = SkillsFor(player);
        int triggered = 0;
        var hitAt = target.Walk.Position(now);
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            bool isUniqueCrit = effectId == UniqueInfernoOnCritEffect;
            bool isOnHit = GloveOnHitEffects.Contains(effectId);
            if (!isUniqueCrit && !isOnHit) continue;

            var gem = SupportedSkill(player, source.Id);
            if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;

            int chance;
            if (isUniqueCrit)
            {
                if (!critical) continue;
                chance = gem.Stats.GetValueOrDefault(Stat.CastOnCritPct);
            }
            else
            {
                int attackChance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerOnHitPct);
                if (attackChance > 0)
                {
                    if (!attack) continue;
                    chance = attackChance;
                }
                else
                {
                    chance = gem.Stats.GetValueOrDefault(Stat.CastOnHitPct);
                }
            }
            if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;

            if (ExecuteGloveEnchantPayloadLocked(player, source.Id, gem, effectId, hitAt, now,
                    isFirestorm: false))
                triggered++;
        }
        return triggered;
    }

    // S-408 (20 glove on-kill enchants: Frost, TheGrave, Thunder, War, Inferno).
    static void QueueGloveEnchantsOnKillLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!victim.Hostile || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornGloveEnchant(player, GloveOnKillEffects))
            return;

        var skills = SkillsFor(player);
        List<(ushort Id, int Effect, string EffectId)>? matches = null;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId || !GloveOnKillEffects.Contains(effectId))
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
                int chance = Math.Max(gem.Stats.GetValueOrDefault(Stat.ChanceToCastOnKillPctTargetSelf),
                    Math.Max(gem.Stats.GetValueOrDefault(Stat.ChanceToCastOnOwnedKillPct),
                        gem.Stats.GetValueOrDefault(Stat.EnchantmentOfWarTriggerOnKillPct)));
                if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;
                bool firestorm = effectId.StartsWith("EnchantmentOfInfernoOnKill", StringComparison.Ordinal);
                ExecuteGloveEnchantPayloadLocked(player, id, gem, effectId, at, now, isFirestorm: firestorm);
            }
        });
    }

    // S-409 (20 glove when-hit / when-crit enchants: Reflection, Light, Winter, Spite, Ire).
    internal static int TriggerGloveEnchantsWhenHitLocked(Player player, double now, uint attacker, bool incomingCritical)
    {
        if (attacker == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasWornGloveEnchant(player, GloveWhenHitEffects))
            return 0;

        var skills = SkillsFor(player);
        int triggered = 0;
        var aim = player.Area.Monsters.TryGetValue(attacker, out var enemy)
            ? enemy.Walk.Position(now) : player.Walk.Position(now);
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId || !GloveWhenHitEffects.Contains(effectId))
                continue;

            var gem = SupportedSkill(player, source.Id);
            if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;

            int critChance = gem.Stats.GetValueOrDefault(Stat.AttackTriggerWhenCriticallyHitPct);
            int chance;
            if (critChance > 0)
            {
                if (!incomingCritical) continue;
                chance = critChance;
            }
            else
            {
                chance = Math.Max(gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct),
                    gem.Stats.GetValueOrDefault(Stat.MeleeCounterattackTriggerOnHitPct));
            }
            if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) continue;

            if (ExecuteGloveEnchantPayloadLocked(player, source.Id, gem, effectId, aim, now, isFirestorm: false))
                triggered++;
        }
        return triggered;
    }

    static bool ExecuteGloveEnchantPayloadLocked(Player player, ushort skillId, SupportedGem gem, string effectId,
        (int X, int Y) centre, double now, bool isFirestorm)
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

        // Apply immediate impact (and schedule Firestorm follow-up impacts when fire_storm_fireball_delay_ms is present).
        ApplyGloveEnchantHitLocked(player, session, skillId, gem, effectId, centre, now);
        if (isFirestorm)
        {
            var playerStats = CharacterPlayerStats(player);
            double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration, 2000),
                playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
            double delay = Math.Max(0.1, gem.Stats.GetValueOrDefault(Stat.FireStormFireballDelayMs, 100) / 1000d);
            int pulses = Math.Clamp((int)Math.Floor(duration / delay), 1, 20);
            int epoch = player.ProjectileEpoch;
            for (int p = 1; p < pulses; p++)
            {
                double offset = p * delay;
                AfterSeconds(player, offset, () =>
                {
                    if (!CurrentGameWork || !player.ProjectileActive(epoch) || player.Closed || player.LeavingArea
                        || player.PlayerLife == 0)
                        return;
                    using var m = ProjectileMutation(player, advance: false);
                    var s = ProjectilesFor(player);
                    if (s.Active) ApplyGloveEnchantHitLocked(player, s, skillId, gem, effectId, centre, AreaTime(player));
                });
            }
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, centre.X, centre.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {effectId} triggered"));
        return true;
    }

    static void ApplyGloveEnchantHitLocked(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, string effectId, (int X, int Y) centre, double now)
    {
        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        bool isAttack = SkillsFor(player).IsAttack(gem.Effect);

        TriggeredAttackHit? attack = null;
        DamagePacket packet, basePacket;
        DamageConversion conversion;
        if (isAttack)
        {
            if (SupportedHitInputsFor(player, skillId, area: true, capturedGem: gem) is not { } inputs) return;
            basePacket = inputs.Raw;
            conversion = inputs.Conversion;
            attack = TriggeredAttackHit.Of(inputs);
            packet = attack.Value.Hit;
        }
        else
        {
            basePacket = DamagePacket.Empty;
            conversion = DamageStats.Conversion(combined, Stats, attack: null);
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
            if (effectId == UniqueInfernoOnCritEffect)
                basePacket = DamageStats.RawAdded(basePacket, Get, spell: true, AddedEffectiveness(player, gem.Effect, gem.Level));
            if (basePacket.IsZero) return;
            var modifiers = gem.Supports.SelectMany(s => s.Stats)
                .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
                .Select(s => (s.Key, s.Value)).ToList();
            packet = new SkillDamageContext(SkillHitKind.Spell, playerStats).Hit(
                PlayerHitDamage.Resolve(basePacket, Get, conversion,
                    spell: true, area: true, projectile: SkillsFor(player).HasType(gem.Effect, "Projectile"),
                    supportModifiers: modifiers, skillTypes: Supports.Of(gem.Effect)?.Types.ToHashSet() ?? []));
        }
        if (packet.IsZero) return;
        int radius = SkillRadius(player, 24, gem.Stats, spell: !isAttack, gem.Effect, playerStats);

        var rng = AreaRng(player);
        var weapon = isAttack ? WeaponFor(player) : null;
        var local = weapon?.LocalSources;
        var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: !isAttack,
            elementalSkill: IsElementalSkill(player, gem.Effect), area: true).ForWeapon(local);
        var mods = HitResistMods(playerStats, gem.Stats, local);
        var penetration = Penetration.Of(playerStats, Stats, isAttack, gem.Stats, local);
        var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
        int critChance = SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0,
            weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
        int baseCritMult = SupportedCriticalMultiplier(player, gem, weapon, playerStats);
        var leech = HitLeechSources(playerStats, isAttack, gem.Stats, local, melee: weapon?.Melee == true);
        string hand = isAttack ? "main_hand" : "spell";
        var context = new AilmentPanelStats.Context(hand, Spell: !isAttack) { WeaponStats = weapon?.LocalSources };
        var ignite = WithIgniteSpread(
            IgniteWithTargetCondition(AilmentPanelStats.Ignite(context, basePacket, conversion, Get, additionalIncreased: 0),
                context, basePacket, conversion, Get, Get, 0, player: player),
            playerStats, gem.Stats, spell: !isAttack, hand);

        foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                || !MonsterPresent(player, id, monster))
                continue;
            uint lifeBefore = monster.Life;
            double arctic = MonsterArcticArmourFactor(monster, ProjectileWorldTime(player));
            if (ApplyItemHitLocked(player, id, monster, now, playerStats, gem, isAttack, critChance,
                baseCritMult, criticalRoll, hitRolls, attack?.Against(rng) ?? packet, mods, penetration, rng, out int damage, out bool critical, out var resisted, out _, out _,
                leech) is not { } accepted)
                continue;
            if (damage > 0 && accepted.Life > 0 && !accepted.StageStarts && ignite.Max > 0)
                foreach (var record in IgniteOnHitLocked(player, id, monster, ignite, critical, now) ?? [])
                    player.Minions.OutputQueue.Add(new(record, $"{effectId} ignite", id, monster));
            var stun = OwnerStun(player, gem.Effect, monster, MonsterArcticInt(damage, arctic), resisted, melee: false,
                spell: !isAttack, critical, playerStats, gem.Stats, lifeBefore, localStunReduction: 0, weaponClass: "");
            if (accepted.StageStarts)
            {
                CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                accepted = accepted with { StageStarts = false };
            }
            if (accepted.Life > 0)
                WitherOnHitLocked(monster, Get, now, rng, player.Id);
            CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, effectId, playerKill: true, skill: gem.Stats, stun: stun);
        }
    }
}
