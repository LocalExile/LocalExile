using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string TriggeredExplosionEffect = "TriggeredExplosion";
    public const string FireBurstOnHitEffect = "FireBurstOnHit";
    public const string IgnitionBlastEffect = "IgnitionBlast";

    public static bool IsItemElementalTriggerEffect(string? effectId) =>
        effectId is TriggeredExplosionEffect or FireBurstOnHitEffect or IgnitionBlastEffect;

    // S-419: FireBurstOnHit (Essence of Hysteria / Settlers runecraft).
    internal static int TriggerItemElementalOnHitLocked(Player player, SpawnedMonster target, bool attack,
        bool critical, double now)
    {
        if (!target.Hostile || target.Invulnerable || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        var skills = SkillsFor(player);
        int triggered = 0;
        var hitAt = target.Walk.Position(now);
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId != FireBurstOnHitEffect) continue;

            var gem = SupportedSkill(player, source.Id);
            if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
            int chance = gem.Stats.GetValueOrDefault(Stat.CastOnHitPct);
            if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) continue;

            if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, hitAt, now,
                    extraFireFlat: 0, baseRadius: 22))
                triggered++;
        }
        return triggered;
    }

    // S-416 (TriggeredExplosion: Fire Burst on kill) & S-420 (IgnitionBlast: ignited enemy death explosion).
    internal static void QueueItemElementalOnKillLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!victim.Hostile || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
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
        (int X, int Y) centre, double now, int extraFireFlat, int baseRadius)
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

        if (!basePacket.IsZero)
        {
            int radius = SkillRadius(player, baseRadius, gem.Stats, spell: true, gem.Effect, playerStats);
            var conversion = DamageStats.Conversion(combined, Stats, attack: null);
            var modifiers = gem.Supports.SelectMany(s => s.Stats).Select(s => (s.Key, s.Value)).ToList();
            var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
            var packet = PlayerHitDamage.Resolve(basePacket, Get, conversion,
                spell: true, area: true, projectile: false, supportModifiers: modifiers, skillTypes: types);
            if (!packet.IsZero)
            {
                var rng = AreaRng(player);
                var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: true,
                    elementalSkill: IsElementalSkill(player, gem.Effect));
                var mods = HitResistMods(playerStats, gem.Stats);
                var penetration = Penetration.Of(playerStats, Stats, spell: true, gem.Stats);
                var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
                int critChance = SkillsFor(player).SpellCritChance(gem.Effect, gem.Level) ?? 0;

                foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
                {
                    if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                        || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                        || !MonsterPresent(player, id, monster))
                        continue;
                    bool critical = critChance > 0
                        && RollCriticalStrike(player, critChance, gem.Stats, attack: false, criticalRoll, playerStats);
                    var (damage, _, resisted, takenRules) = ResolveMonsterHit(monster,
                        packet.Roll(rng, hitRolls.DamageExtraRolls), critical: critical, attack: false, now, mods,
                        PenetrationAgainst(player, id, now, penetration),
                        hitRolls.InvertsResistance(rng), rng, trapOrMine: false, spell: true);
                    int chaos = MonsterHitChaosDamage(monster, resisted, spell: true, now, damage, takenRules);
                    if (ApplyTypedMonsterHitLocked(player, monster, damage, chaos, playerStats: playerStats) is not { } accepted)
                        continue;
                    if (accepted.StageStarts)
                    {
                        CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                        accepted = accepted with { StageStarts = false };
                    }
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
}
