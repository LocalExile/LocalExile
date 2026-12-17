using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string StalkingPustuleEffect = "StalkingPustule";

    // Duskblight: "Trigger Level 15 Stalking Pustule on Kill" (100% chance, 2000 ms cooldown, consumes 1 corpse
    // for 9% monster max life chaos explosion + spawns a homing chaos orb up to 13 active cores).
    static void QueueStalkingPustuleOnKillLocked(Player player, SpawnedMonster victim, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !victim.Hostile)
            return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { EffectId: StalkingPustuleEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;

        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.ChanceToCastOnKillPct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        ushort skillId = source.Id;
        int effect = gem.Effect;
        player.Area.Defer(_ =>
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !player.ProjectileActive(epoch)
                || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player))
                return;

            using var mutation = ProjectileMutation(player, advance: false);
            var session = ProjectilesFor(player);
            if (!session.Active) return;

            var live = SupportedSkill(player, skillId);
            if (live.Effect != effect || live.WornGrant is not { EffectId: StalkingPustuleEffect } grant
                || IsInactive(player, grant.Host)
                || GemSkillInstanceDisabled(player, live.Effect, skillId, triggered: true) is not null)
                return;

            double now = ProjectileWorldTime(player);
            if (!DetonateDeadCorpseNearLocked(player, at, StalkingPustuleEffect, now)) return;

            var cooldown = CooldownForSkill(player, skillId);
            if (cooldown is not null)
            {
                if (!TryBeginCooldownUseCore(player, live.Effect, cooldown, instant: true, () => { }, out var ticket,
                        null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                        cooldownAt: now)
                    || ticket?.TryExecute(player, live.Effect) != true)
                    return;
                ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
                session.Enqueue(() => SendNativeCooldownRefresh(player));
            }

            bool Current() => session.Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                && player.ProjectileActive(epoch) && !player.Closed && !player.LeavingArea && !player.Paused
                && player.PlayerLife > 0;

            session.ReleaseVolatileDead(skillId, at, now, Current,
                (centre, radius, time) => ApplyStalkingPustuleOrbHitLocked(player, session, skillId, live, centre, radius, time));

            var action = InstanceProtocol.InstantAction(player.Id, skillId, at.X, at.Y,
                sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Stalking Pustule triggered on kill"));
        });
    }

    static void ApplyStalkingPustuleOrbHitLocked(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, (int X, int Y) centre, int radius, double now)
    {
        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        int minChaos = gem.Stats.GetValueOrDefault(Stat.SpellMinimumBaseChaosDamage);
        int maxChaos = gem.Stats.GetValueOrDefault(Stat.SpellMaximumBaseChaosDamage);
        if (maxChaos <= 0) return;

        double effectiveness = AddedEffectiveness(player, gem.Effect, gem.Level);
        var basePacket = DamageStats.RawAdded(DamagePacket.Of(DamageType.Chaos, minChaos, maxChaos),
            Get, spell: true, effectiveness);
        var conversion = DamageStats.Conversion(combined, Stats, attack: null);
        var modifiers = gem.Supports.SelectMany(s => s.Stats)
            .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
            .Select(s => (s.Key, s.Value)).ToList();
        var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        var packet = new SkillDamageContext(SkillHitKind.Spell, playerStats).Hit(PlayerHitDamage.Resolve(basePacket, Get, conversion,
            spell: true, area: true, projectile: false, supportModifiers: modifiers, skillTypes: types));
        if (packet.IsZero) return;

        var rng = AreaRng(player);
        var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: true, area: true);
        var mods = HitResistMods(playerStats, gem.Stats);
        var penetration = Penetration.Of(playerStats, Stats, attack: false, gem.Stats);
        var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
        int critChance = SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0,
            weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
        int baseCritMult = SupportedCriticalMultiplier(player, gem, null, playerStats);
        var ailmentRows = AilmentPanelStats.Compute(new("spell", Spell: true),
            basePacket, conversion, Get);
        var poison = PoisonSettingsFrom(ailmentRows, "spell", Get, player: player);
        var leech = HitLeechSources(playerStats, attack: false, gem.Stats);

        foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                || !MonsterPresent(player, id, monster))
                continue;
            if (ApplyItemHitLocked(player, id, monster, now, playerStats, gem, false, critChance,
                baseCritMult, criticalRoll, hitRolls, packet, mods, penetration, rng, out int damage,
                out bool critical, out var resisted, out _, out _, leech, canCull: true) is not { } accepted)
                continue;
            if (damage > 0 && accepted.Life > 0 && !accepted.StageStarts
                && TryPoisonOnHitLocked(player, monster, resisted, spell: true, critical, playerStats,
                    gem.Stats, poison, now, rng, out _, out _))
            {
                player.Area.ActivePoisonMonsters.Add(id);
                ShowPoisonBuff(player, id, monster, PoisonBuffToShow(player, monster, now));
            }
            if (accepted.StageStarts)
            {
                CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                accepted = accepted with { StageStarts = false };
            }
            ChargesOnHit(player, monster, critical, spell: true, criticalUse: criticalRoll, effect: gem.Effect, level: gem.Level, skillStats: gem.Stats);
            CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, "Stalking Pustule", playerKill: true, skill: gem.Stats);
        }
    }
}
