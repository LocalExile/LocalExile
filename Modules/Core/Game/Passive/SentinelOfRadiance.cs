using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string SentinelOfRadianceEffect = "SummonSentinelOfRadiance";
    public const string SentinelOfRadianceHardModeEffect = "SummonSentinelOfRadianceHardMode";
    public const string SentinelOfRadianceFamily = "SentinelOfRadiance";

    // DisplayMinionMonsterType 23 -> MonsterVarieties[1383] in data/client.db (3.29.3c/d).
    public const string SentinelOfRadianceVariety = "Metadata/Monsters/Axis/AxisEliteSoldierRadiance";

    // BuffDefinitions[2255] radiant_sentinel_burning_aura (Visual=1165, StatsKeys=['base_fire_damage_taken_per_minute']).
    public const ushort RadiantSentinelBurningAuraBuffRow = 2255;

    static readonly SummonCatalog.Definition SentinelOfRadianceDef = new(
        SentinelOfRadianceEffect, SentinelOfRadianceFamily, SentinelOfRadianceVariety,
        LimitStat: 0, CountStat: 0, Persistent: false, Corpse: false, Follows: true, Targetable: true)
    { LimitWithoutStat = 1 };

    static readonly SummonCatalog.Definition SentinelOfRadianceHardModeDef = new(
        SentinelOfRadianceHardModeEffect, SentinelOfRadianceFamily, SentinelOfRadianceVariety,
        LimitStat: 0, CountStat: 0, Persistent: false, Corpse: false, Follows: true, Targetable: true)
    { LimitWithoutStat = 1 };

    static bool IsSentinelOfRadianceSkill(string? effectId) =>
        effectId is SentinelOfRadianceEffect or SentinelOfRadianceHardModeEffect;

    sealed class SentinelBurningField
    {
        public uint SentinelId;
        public double LastAt;
        public readonly HashSet<uint> BuffedTargets = [];
        public readonly HashSet<uint> CurrentlyBurning = [];
        public readonly List<uint> StaleBuffs = [];
        public readonly List<uint> StaleCarry = [];
        public readonly Dictionary<uint, (SpawnedMonster Target, double Remainder)> Carry = new();
    }

    static readonly RuleTable<Player, SentinelBurningField> SentinelBurningFields = new();

    /// <summary>The player's currently living Sentinel of Radiance fighter, or null if none is alive.</summary>
    public static GolemState.Golem? LivingSentinelOfRadiance(Player player)
    {
        foreach (var fighter in player.Summons.Fighters.Values)
            if (fighter.Definition.Kind == SentinelOfRadianceFamily && GolemCurrent(player, fighter)
                && !fighter.Monster.Dead && fighter.Monster.Life > 0
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(fighter.Id), fighter.Monster))
                return fighter;
        return null;
    }

    /// <summary>
    /// Incoming-damage hook (called in <c>IncomingDamage.cs</c> <c>DamagePlayerHitFrom</c> right after
    /// <c>MinionsTakeOwnerHitLocked</c>): diverts <c>damage_removed_from_radiant_sentinel_before_life_or_es_%</c>
    /// (20% on Radiant Crusade) of hit damage from the player to the living Sentinel of Radiance's Life.
    /// Returns the amount actually removed from the Sentinel's Life.
    /// </summary>
    public static int RadiantSentinelTakeOwnerHitLocked(Player player, int damage, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (damage <= 0) return 0;
        int pct = Math.Clamp(GolemStat(stats, Stat.DamageRemovedFromRadiantSentinelBeforeLifeOrEsPct), 0, 100);
        if (pct <= 0) return 0;
        var sentinel = LivingSentinelOfRadiance(player);
        if (sentinel is null || GolemIgnoresDots(sentinel)
            || sentinel.Monster.Effects[Stat.BaseCannotBeDamaged] != 0)
            return 0;
        int share = (int)((long)damage * pct / 100);
        if (share <= 0) return 0;
        return TakeMinionLifeLocked(player, sentinel, share, now);
    }

    /// <summary>Spawns the Sentinel of Radiance after its cast releases, with the skill's level cap and one indefinite summon.</summary>
    public static async Task<uint> SummonSentinelOfRadianceAsync(Player player, ushort skillId, string effectId,
        (int X, int Y) aim, Func<bool>? current = null)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player))
            return 0;
        var supported = SupportedSkill(player, skillId);
        if (SkillsFor(player).EffectId(supported.Effect) != effectId) return 0;
        var playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
        if (!CanHaveMinion(playerStats, OwnedMinionFamily.Other) || !DarkMonarchAllows(SentinelOfRadianceFamily, playerStats))
            return 0;
        if (Monsters.Find(SentinelOfRadianceVariety) is not { Supported: true } variety) return 0;

        var rules = CombatLifetime;
        bool StillValid() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules)
            && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !InTown(player)
            && (current is null || current());
        if (!StillValid()) return 0;

        int maxLevel = GolemStat(supported.Stats, Stat.MinionActorLevelIsUserLevelUpToMaximum);
        if (maxLevel <= 0) maxLevel = 85;
        byte level = (byte)Math.Clamp(Math.Min(player.Pools.Level, maxLevel), 1, 100);

        var summonDef = effectId == SentinelOfRadianceHardModeEffect ? SentinelOfRadianceHardModeDef : SentinelOfRadianceDef;
        var nativeDef = new GolemCatalog.Definition(supported.Effect, effectId, SentinelOfRadianceFamily,
            SentinelOfRadianceVariety, 0, [], false, false, IsGolem: false);

        double now = AreaTime(player);
        var fighter = new GolemState.Golem(0, null!, nativeDef, skillId)
        {
            GemLevel = supported.Level,
            Quality = supported.Quality,
            Own = new(supported.Stats),
            Player = new(playerStats),
            Limit = 1,
            SummonedAt = now,
            LastStep = now,
        };
        var spawnAt = player.Layout.WalkableFor(aim.X, aim.Y, Math.Clamp(variety.ObjectSize - 1, 0, 127))
            ? aim
            : NextToPlayer(player, Math.Clamp(variety.ObjectSize - 1, 0, 127));
        ApplyMinionRadiantFaith(player, fighter, now, spawnAt);
        var mods = GolemModifiers(player, fighter, playerStats, now);
        var pools = GolemPools.Calculate(Monsters, variety, level, fighter, playerStats, mods.Effects);
        uint transportMaximum = pools.Fatal ? 1 : pools.MaximumLife;
        uint maximumEnergyShield = NativeEnergyShield(pools.MaximumEnergyShield);
        uint energyShield = maximumEnergyShield;
        if (!pools.Fatal)
        {
            fighter.Abilities = GolemAbilities(player, variety, level, fighter, playerStats, now);
            fighter.Skills = GolemNativeSkills(player, level, fighter.Abilities);
        }

        // Remove any previous Sentinel of Radiance (max 1 active).
        using (ProjectileMutation(player, advance: false))
        {
            if (!StillValid()) return 0;
            foreach (var existing in player.Summons.Fighters.Values
                .Where(g => g.Definition.Kind == SentinelOfRadianceFamily).ToArray())
                RemoveSummonLocked(player, existing, AreaTime(player), dies: false);
        }

        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, spawnAt.X, spawnAt.Y,
            friendly: true, mods: mods, unrisen: false, extraStats: MinionStats, ownedSkills: fighter.Skills,
            ownedMaximumLife: transportMaximum, ownedMaximumEnergyShield: maximumEnergyShield,
            ownedEnergyShield: energyShield, damagedLife: pools.Fatal ? 1 : transportMaximum,
            ownedInitialDeath: pools.Fatal,
            ownedCurrent: StillValid,
            owned: (actorId, monster) =>
            {
                double committed = AreaTime(player);
                fighter.Id = actorId;
                fighter.Monster = monster;
                fighter.SummonedAt = fighter.LastStep = committed;
                fighter.ShieldPool.SetMaximum(maximumEnergyShield, refill: true);
                monster.Mods = mods;
                monster.NoRewards = true;
                monster.Aggro = true;
                player.Summons.Fighters[actorId] = fighter;
                player.Summons.Definitions[actorId] = summonDef;
                player.Summons.Until[actorId] = double.PositiveInfinity;
                player.Minions.Add(new(actorId, monster, effectId, SentinelOfRadianceFamily)
                {
                    Until = double.PositiveInfinity,
                    Teleports = true,
                });
                player.Minions.StatRevision++;
                MarkPlayerStats(player, PlayerStatStep.Sources);
                MarkPlayerStats(player, PlayerStatStep.Golems);
                if (pools.Fatal) GolemDieLocked(player, fighter, committed, emitLife: false);
                else TrackMinionRadiantFaith(player, fighter);
            });

        if (id != 0)
            Console.WriteLine($"[gateway] {player.Connection.Remote} Sentinel of Radiance 0x{id:x} summoned (L{level}, {transportMaximum} life)");
        return id;
    }

    /// <summary>
    /// Computes the Sentinel of Radiance's burning aura radius (base 40 cells from
    /// <c>radiant_sentinel_minion_burning_effect_radius</c>, scaled by minion AoE) and base Fire DoT DPS
    /// (<c>radiant_sentinel_minion_fire_%_of_life_to_deal_nearby_per_minute</c> = 1200%/min = 20% of max life/sec,
    /// scaled by minion area Fire DoT modifiers).
    /// </summary>
    public static (double Radius, double Dps) SentinelBurningAuraProfile(GolemState.Golem sentinel)
    {
        int baseRadius = GolemStat(sentinel.Own, Stat.RadiantSentinelMinionBurningEffectRadius);
        if (baseRadius <= 0) baseRadius = 40;
        int pctPerMinute = GolemStat(sentinel.Own, Stat.RadiantSentinelMinionFirePctOfLifeToDealNearbyPerMinute);
        if (pctPerMinute <= 0) return (0, 0);
        double baseDps = sentinel.Monster.MaxLife * (pctPerMinute / 6000.0);
        double dps = MinionFireDamage(sentinel, baseDps, damageOverTime: true);
        double radius = MinionFireRadius(sentinel, baseRadius);
        return (radius, dps);
    }

    /// <summary>
    /// Steps the Sentinel of Radiance's burning damage aura around its live position, applying Fire DoT to all
    /// hostile monsters inside its burning radius and presenting <c>radiant_sentinel_burning_aura</c> (2255).
    /// </summary>
    public static void TickSentinelBurningAuraLocked(Player player, double now)
    {
        var sentinel = player.PlayerLife > 0 && !InTown(player) ? LivingSentinelOfRadiance(player) : null;
        if (sentinel is null)
        {
            ClearSentinelBurningAuraLocked(player);
            return;
        }
        var (radius, dps) = SentinelBurningAuraProfile(sentinel);
        dps *= LoyalFewDamageDealt(player, sentinel.Player, now);
        if (dps <= 0 || radius <= 0)
        {
            ClearSentinelBurningAuraLocked(player);
            return;
        }
        if (!SentinelBurningFields.TryGetValue(player, out var field))
        {
            field = SentinelBurningFields.GetOrCreateValue(player);
            field.SentinelId = sentinel.Id;
            field.LastAt = now;
            return;
        }
        if (field.SentinelId != 0 && field.SentinelId != sentinel.Id)
        {
            foreach (uint oldId in field.BuffedTargets)
                player.Area.Buffs.Clear(oldId, RadiantSentinelBurningAuraBuffRow, field.SentinelId);
            field.BuffedTargets.Clear();
        }
        field.SentinelId = sentinel.Id;
        double elapsed = Math.Max(0, now - field.LastAt);
        field.LastAt = Math.Max(field.LastAt, now);
        if (elapsed == 0) return;

        var origin = sentinel.Monster.Walk.Position(now);
        uint dpmValue = (uint)Math.Clamp(Math.Round(dps * 60.0), 1, uint.MaxValue);
        field.CurrentlyBurning.Clear();

        foreach (var (id, target) in player.Area.MonstersNear(origin, radius + 16))
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable
                || target.EntranceGrace || target.NonTargetable || target.ScriptHeld || target.Asleep) continue;
            var at = target.Walk.Position(now);
            if (Dist(origin, at) > radius + LivingCollision.Size(target)) continue;

            field.CurrentlyBurning.Add(id);
            if (field.BuffedTargets.Add(id))
                player.Area.Buffs.Set(id, new(RadiantSentinelBurningAuraBuffRow, sentinel.Id, Values: [dpmValue]));

            double total = dps * elapsed * MonsterDotTakenOver(target, DamageType.Fire, now - elapsed, now, now);
            if (field.Carry.TryGetValue(id, out var carry) && ReferenceEquals(carry.Target, target))
                total += carry.Remainder;
            int damage = (int)Math.Min(int.MaxValue, Math.Floor(total));
            field.Carry[id] = (target, total - Math.Floor(total));
            if (damage == 0) continue;

            uint lifeBefore = target.Life;
            uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, target);
            int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, target, damage, chaos: false, now);
            bool stageStarts = false;
            if (lifeDamage > 0)
            {
                using var _ = new FloorDamageScope(FloorDamageSource.Proxy(player));
                (target.Life, stageStarts) = TakeOwnerDamageLocked(player, target, lifeDamage);
            }
            if (!target.EntranceGrace && !target.NonTargetable) target.Aggro = target.Life > 0;
            if (target.Life == 0)
            {
                target.Dead = true;
                CleanupDeadMonsterLocked(player.Area, id, target);
                CollectVaalSoulAtDeathLocked(player, target);
                OwnedKillLocked(target, 0);
                TriggerElementalRelicLocked(player, target, hit: false, killed: true, origin);
            }
            else if (target.Life == 1) OwnedKillLocked(target, 1);
            ReportMonsterDotLocked(player, id, target, DamageType.Fire, damage, lifeBefore, shieldBefore, now);
            if (stageStarts) CommitBossStage(player, id, target, now);
            CommitAcceptedHitLocked(player, id, target, new(target.Life, false), damage, now,
                "Sentinel of Radiance burning aura", playerKill: false, damageOverTime: true, killerId: sentinel.Id);
            if (target.Life == 0)
                ResolveCursedMinionKillLocked(player, id, target, sentinel.Monster, sentinel.Own, now);
        }

        field.StaleBuffs.Clear();
        foreach (uint oldId in field.BuffedTargets)
            if (!field.CurrentlyBurning.Contains(oldId))
                field.StaleBuffs.Add(oldId);
        for (int i = 0; i < field.StaleBuffs.Count; i++)
        {
            uint oldId = field.StaleBuffs[i];
            player.Area.Buffs.Clear(oldId, RadiantSentinelBurningAuraBuffRow, sentinel.Id);
            field.BuffedTargets.Remove(oldId);
        }
        field.StaleCarry.Clear();
        foreach (var (id, carry) in field.Carry)
            if (carry.Target.Dead || player.Area.Monsters.GetValueOrDefault(id) != carry.Target)
                field.StaleCarry.Add(id);
        for (int i = 0; i < field.StaleCarry.Count; i++)
            field.Carry.Remove(field.StaleCarry[i]);
    }

    static void ClearSentinelBurningAuraLocked(Player player)
    {
        if (!SentinelBurningFields.TryGetValue(player, out var field)) return;
        if (player.Area is not null && field.SentinelId != 0)
            foreach (uint id in field.BuffedTargets)
                player.Area.Buffs.Clear(id, RadiantSentinelBurningAuraBuffRow, field.SentinelId);
        field.BuffedTargets.Clear();
        field.CurrentlyBurning.Clear();
        field.StaleBuffs.Clear();
        field.StaleCarry.Clear();
        field.Carry.Clear();
        field.SentinelId = 0;
        SentinelBurningFields.Remove(player);
    }
}
