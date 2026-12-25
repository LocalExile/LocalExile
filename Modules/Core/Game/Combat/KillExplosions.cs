using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;
using DamageConversion = GameServer.Core.World.DamageConversion;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageRange = GameServer.Core.World.DamageRange;
using DamageType = GameServer.Core.World.DamageType;

public static partial class Game
{
    const uint CursedCorpseBlast = Stat.EnemiesNearCursedCorpsesAreBlindedAndExplodeOnDeathForPctLifeAsPhysicalDamage;

    static readonly ConditionalWeakTable<GameArea, SortedDictionary<uint, SpawnedMonster>> AreaCursedCorpses = new();

    static SortedDictionary<uint, SpawnedMonster> CursedCorpsesOf(GameArea area) =>
        AreaCursedCorpses.GetValue(area, static world =>
        {
            var corpses = new SortedDictionary<uint, SpawnedMonster>();
            foreach (var (id, corpse) in world.Monsters)
                if ((corpse.Dead || corpse.Life == 0) && !corpse.CorpseConsumed
                    && corpse.Curses.Applications.Any(c => c.RemainsOnDeath))
                    corpses.Add(id, corpse);
            return corpses;
        });

    static void RememberCursedCorpse(Player player, uint id, SpawnedMonster corpse) =>
        RememberCursedCorpse(player.Area, id, corpse);

    static void RememberCursedCorpse(GameArea area, uint id, SpawnedMonster corpse)
    {
        if (!corpse.CorpseConsumed && corpse.Curses.Applications.Any(c => c.RemainsOnDeath))
        {
            var corpses = CursedCorpsesOf(area);
            lock (corpses) corpses[id] = corpse;
        }
    }

    static IReadOnlyList<(uint Id, (int X, int Y) At, int Percent)> OwnCursedCorpses(Player player, double now,
        int playerPercent, SpawnedMonster? except = null)
    {
        var fighters = player.Summons.Fighters;
        int GuardianPercent(GolemState.Golem guardian) =>
            guardian.Definition.Kind == "AnimatedGuardian" && !guardian.Monster.Dead && guardian.Monster.Life > 0
                && GolemCurrent(player, guardian) ? guardian.Monster.Effects[CursedCorpseBlast] : 0;

        bool HasGuardianSource()
        {
            foreach (var fighter in fighters.Values)
                if (GuardianPercent(fighter) > 0) return true;
            return false;
        }
        if (playerPercent <= 0 && !HasGuardianSource()) return [];
        var area = player.Area;
        var corpses = CursedCorpsesOf(area);
        var result = new List<(uint Id, (int X, int Y) At, int Percent)>();
        lock (corpses)
        {
            List<uint>? expired = null;
            foreach (var (id, corpse) in corpses)
            {
                bool hasActiveCurse = false;
                int percent = 0;
                if (!corpse.CorpseConsumed && ReferenceEquals(area.Monsters.GetValueOrDefault(id), corpse))
                {
                    foreach (var curse in corpse.Curses.Applications)
                    {
                        if (!curse.RemainsOnDeath || curse.Until <= now) continue;
                        hasActiveCurse = true;
                        if (ReferenceEquals(corpse, except)) break;
                        int source = curse.Caster == player.Id ? playerPercent
                            : fighters.GetValueOrDefault(curse.Caster) is { } guardian ? GuardianPercent(guardian) : 0;
                        percent = Math.Max(percent, source);
                    }
                }
                if (!hasActiveCurse) (expired ??= []).Add(id);
                else if (percent > 0) result.Add((id, corpse.Walk.Position(now), percent));
            }
            if (expired is not null)
                foreach (uint id in expired) corpses.Remove(id);
        }
        return result;
    }

    public readonly record struct KillEquipmentSnapshot(int CursedCorpsePhysicalPct, int PrideChance, int CursedVictimChaosChance)
    {
        public int BannerPhysicalChance { get; init; }
        public int FungalChaosChance { get; init; }
        public bool Any => CursedCorpsePhysicalPct > 0 || PrideChance > 0 || CursedVictimChaosChance > 0
            || BannerPhysicalChance > 0 || FungalChaosChance > 0;
    }

    static KillEquipmentSnapshot CaptureKillEquipment(Player player, SpawnedMonster victim, (int X, int Y) at, double now,
        IReadOnlyDictionary<uint, int>? stats = null)
    {
        stats ??= PlayerStatValues(player);
        int corpsePercent = 0;
        foreach (var corpse in OwnCursedCorpses(player, now, stats.GetValueOrDefault(CursedCorpseBlast), victim))
            if (Dist(corpse.At, at) <= KillExplosionRadius)
                corpsePercent = Math.Max(corpsePercent, corpse.Percent);
        int prideChance = stats.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePctWhileUsingPride);
        if (prideChance != 0 && ReservationAura(player, "Pride") is null) prideChance = 0;
        int bannerChance = stats.GetValueOrDefault(Stat.BannerAffectedEnemiesExplodeFor10PctLifeAsPhysicalOnKillChancePct);
        if (bannerChance > 0 && (!Banners.TryGetValue(player, out var owner) || owner.Active is not { } banner
            || player.Instance is not { } instance || !AreaBanners.TryGetValue(instance, out var placed)
            || !placed.ContainsKey(banner.Object) || now >= banner.Until || Dist(at, banner.At) > banner.Radius))
            bannerChance = 0;
        int fungalChance = stats.GetValueOrDefault(Stat.EnemiesKilledOnFungalGroundExplodeFor10PctChaosDamagePctChance);
        if (fungalChance > 0 && !OnFungalGround(player, at, now)) fungalChance = 0;
        return new(corpsePercent, prideChance,
            victim.CursedAtDeath ? stats.GetValueOrDefault(Stat.ExplodeCursedEnemiesFor25PctLifeAsChaosOnKillChancePct) : 0)
            { BannerPhysicalChance = bannerChance, FungalChaosChance = fungalChance };
    }

    static void CaptureEquippedHitExplosionLocked(SpawnedMonster target, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (target.Life == 0 && target.Hostile && playerStats.GetValueOrDefault(Stat.ExplodeOnKillPctFireDamageToDeal) is > 0 and var percent)
            target.HitFireExplosionPercent = percent;
    }

    sealed record AttackKillExplosion(int PhysicalChance, int WandChaosChance);
    static readonly RuleTable<SpawnedMonster, object> ChestExplosions = new();
    static readonly RuleTable<SpawnedMonster, AttackKillExplosion> AttackKillExplosions = new();
    sealed record WarcryTaunt(uint Caster, double Until);
    static readonly RuleTable<SpawnedMonster, WarcryTaunt> WarcryTauntedUntil = new();

    internal static void MarkWarcryTaunted(SpawnedMonster monster, uint caster, double until) =>
        WarcryTauntedUntil.AddOrUpdate(monster, new(caster, until));

    internal static void ClearWarcryTaunted(SpawnedMonster monster) =>
        WarcryTauntedUntil.Remove(monster);

    internal static void ClearWarcryTauntedBy(SpawnedMonster monster, uint caster)
    {
        if (WarcryTauntedUntil.TryGetValue(monster, out var taunt) && taunt.Caster == caster)
            WarcryTauntedUntil.Remove(monster);
    }

    internal static bool WasWarcryTaunted(SpawnedMonster monster, uint caster, double now) =>
        WarcryTauntedUntil.TryGetValue(monster, out var taunt) && taunt.Caster == caster && now < taunt.Until;

    static void CaptureAttackKillEffectsLocked(SpawnedMonster victim, IReadOnlyDictionary<uint, int> stats, bool wand = false)
    {
        if (victim.Life != 0 || !victim.Hostile) return;
        if (stats.GetValueOrDefault(Stat.ChanceToGainOnslaughtOnKillWithAttacksPct) is int chance and > 0)
            AttackKillOnslaughts.AddOrUpdate(victim, new(chance));
        int physical = stats.GetValueOrDefault(Stat.EnemiesExplodeOnDeathByAttackFor10PctLifeAsPhysicalDamage);
        int chaos = wand ? stats.GetValueOrDefault(Stat.EnemiesExplodeOnDeathByWandHitFor25PctLifeAsChaosDamagePctChance) : 0;
        if (physical > 0 || chaos > 0)
            AttackKillExplosions.AddOrUpdate(victim, new(Math.Max(0, physical), Math.Max(0, chaos)));
    }

    // Secondary kill-explosion damage: global/type/area modifiers and conversion apply, but attack/spell modifiers
    // and their added damage do not. Keep the fixed 25-cell KillExplosionRadius unchanged.
    internal static DamagePacket OriathExplosionPacket(uint maximumLife, DamageType element,
        IReadOnlyDictionary<uint, int> player) => SecondaryKillExplosionPacket(maximumLife, element, 10, player);

    static readonly string[] SecondaryKillExplosionInputs = ["max_life", "life_pct"];

    internal static DamagePacket SecondaryKillExplosionPacket(uint maximumLife, DamageType type, long percent,
        IReadOnlyDictionary<uint, int> player, DamageConversion? conversion = null)
    {
        if (percent <= 0 || maximumLife == 0) return DamagePacket.Empty;
        int Get(uint key) => player.GetValueOrDefault(key);
        double raw = (double)maximumLife * percent / 100;
        if (Quantities.HasOverrides)
            raw = Quantities.OfDouble("secondary_kill_explosion_base", raw, SecondaryKillExplosionInputs, [maximumLife, percent]);
        return PlayerHitDamage.Resolve(DamagePacket.Of(type, raw, raw), Get,
            conversion ?? DamageStats.Conversion(player, Stats, attack: null), spell: false, area: true, secondary: true);
    }

    // PlayerHitDamage.Resolve already applied Enfeeble to the packet before the area hit is rolled.
    internal static HitRollModifiers CorpseExplosionRolls(IReadOnlyDictionary<uint, int> stats) =>
        HitRollsFor(stats) with { AreaHit = true, EnfeebleDamageMorePct = 0 };

    /// <summary>A secondary explosion's critical chance: the skill's own (non-weapon) chance for a skill explosion (0
    /// for a non-skill one), plus flat added base chance and the global/skill increased and more chance modifiers, then
    /// the target-state modifiers. Secondary damage is neither an attack nor a spell, so typed attack/spell additions
    /// are left out.</summary>
    internal static int SecondaryExplosionCriticalChance(Player player, uint targetId, int baseChancePermyriad,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats = null,
        WeaponProfile? capturedWeapons = null)
    {
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint key) => skillStats?.GetValueOrDefault(key) ?? 0;
        var weapons = capturedWeapons ?? WeaponProfileFor(player, activeSet: true);
        int chance = SecondaryCriticalChance(baseChancePermyriad, weapons, Player, Skill);
        return CriticalChanceOn(player, targetId, chance, null);
    }

    internal static bool RollSecondaryExplosionCritical(Player player, uint targetId, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats,
        int baseChancePermyriad, double now, WeaponProfile? capturedWeapons = null)
    {
        if (!CanCritTarget(target, playerStats, now) || CriticalProhibitedBy(playerStats, attack: false, own: skillStats))
            return false;
        return RollSecondaryCriticalStrike(player, SecondaryExplosionCriticalChance(player, targetId,
            baseChancePermyriad, playerStats, skillStats, capturedWeapons), playerStats, skillStats);
    }

    static readonly IReadOnlyDictionary<uint, int> NeverShockSkillStats =
        new Dictionary<uint, int> { [Stat.NeverShock] = 1 };
    static readonly IReadOnlyDictionary<uint, int> NeverIgniteSkillStats =
        new Dictionary<uint, int> { [Stat.NeverIgnite] = 1 };

    /// <summary>The outgoing rolls for one secondary explosion target: damage multipliers, double/triple damage,
    /// per-hit area chance, chaos gain and per-type luck, then strike-damage rules. The packet's ranges are rolled
    /// once here; mitigation follows.</summary>
    internal static DamagePacket RollSecondaryExplosionDamage(HitRollModifiers rolls, DamagePacket packet,
        SpawnedMonster target, bool critical, double now, Random random,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        var resolved = rolls.Against(target, now).ForCriticalStrike(critical, playerStats, skillStats);
        if (!critical && resolved.NonCritLightningLucky && resolved.DamageExtraRolls == 0
            && resolved.ElementalExtraRolls == 0 && resolved.LightningExtraRolls == 0)
            resolved = resolved with { LightningExtraRolls = 1 };
        var contact = resolved.RollOutgoingHit(packet, random);
        return HitRollModifiers.ApplyStrikeDamage(contact, critical, playerStats);
    }

    /// <summary>The ignite a secondary explosion hit can inflict from its raw packet and conversion, using the same
    /// ailment panel the shared explosions use.</summary>
    internal static MonsterIgnites.Settings SecondaryExplosionIgniteSettings(Player player, DamagePacket raw,
        DamageConversion conversion, Func<uint, int> get, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        var rows = AilmentPanelStats.Ignite(new("secondary", Spell: false), raw, conversion, get, 0);
        return WithIgniteSpread(IgniteSettingsFrom(rows, "secondary", get, player),
            playerStats, skillStats, spell: false, hand: "secondary");
    }

    /// <summary>Applies a secondary explosion hit's on-hit effects (elemental ailments, poison, blind, curses, marks,
    /// exposure, wither, taunt and the other shared on-hit hooks) with the player/skill ownership flags.</summary>
    internal static void ApplySecondaryExplosionOnHitLocked(Player player, uint targetId, SpawnedMonster target,
        DamagePacket mitigated, bool critical, int criticalMultiplier,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats,
        int sourceEffect, bool playerOwned, (int X, int Y) at, double now, Random random,
        MonsterPoisons.Settings poison, BlindHitInput blind,
        bool playerHit = true, bool playerAilmentOwned = true)
    {
        AilmentsOnHitLocked(player, targetId, target, mitigated, spell: false, critical, criticalMultiplier,
            playerStats, skillStats, now, random, sourceEffect: sourceEffect, poison: poison, blind: blind,
            hitOrigin: at, playerHit: playerHit && playerOwned, playerAilmentOwned: playerAilmentOwned && playerOwned,
            areaHit: true, secondaryHit: true);
    }

    internal static void SecondaryExplosionIgnite(Player player, uint targetId, SpawnedMonster target,
        MonsterIgnites.Settings settings, DamagePacket hitPacket, bool critical, double now,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats, bool playerOwned)
    {
        if (settings.Seconds <= 0 || !settings.CanIgnite(hitPacket)) return;
        IgniteOnHitLocked(player, targetId, target, settings, critical, now, default(AttackAilmentGains), out _,
            playerIgnite: playerOwned, ownIgnite: playerOwned, playerStats: playerStats, skillStats: skillStats,
            ailmentOwned: playerOwned);
    }

    // Call it before the hit is applied.
    internal static StunHit SecondaryExplosionStun(Player player, int sourceEffect, SpawnedMonster target,
        int damage, DamagePacket mitigated, bool critical, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, bool playerOwned)
    {
        var stun = OwnerStun(player, sourceEffect, target, damage, mitigated, melee: false, spell: false, critical,
            playerStats, skillStats, localStunReduction: 0, weaponClass: "", secondary: true);
        return playerOwned ? stun : stun.NotThePlayers();
    }

    sealed record SkillCorpseExplosionContact(int Effect, IReadOnlyDictionary<uint, int> Caster,
        IReadOnlyDictionary<uint, int> Skill, bool PlayerOwned, ushort? SkillId = null);

    static bool CanPoisonWithSecondaryExplosion(Func<uint, int> get) =>
        get(Stat.BaseChanceToPoisonOnHitPct) > 0 || get(Stat.ChaosDamageChanceToPoisonPct) > 0
        || get(Stat.ChanceToPoisonPctVsCursedEnemies) > 0 || get(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies) > 0
        || get(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) > 0;

    static MonsterPoisons.Settings SecondaryExplosionPoison(Player player, DamagePacket basis, DamageConversion conversion, Func<uint, int> get)
    {
        var profile = AilmentPanelStats.Compute(new("secondary", Spell: false) { CapturePoisonAgainstVines = true }, basis, conversion, get);
        return PoisonSettingsFrom(profile, "secondary", get, player: player);
    }

    static void ReleaseSkillCorpseExplosion(ProjectileSession session, uint corpseId, SpawnedMonster corpse,
        (int X, int Y) at, double now, int radius, DamagePacket basis, Func<DamagePacket, DamagePacket> resolveHit,
        IReadOnlyDictionary<uint, int> playerStats, Penetration.PerType penetration, int cannotPenetrate, string skill, SkillCorpseExplosionContact? source = null,
        Cull? cull = null, LeechSources? leech = null,
        MonsterIgnites.Settings ignite = default, bool playerOwned = true, bool consumeCorpse = true,
        DamageConversion? conversion = null, int baseCriticalChance = 0, double ailmentMore = 1,
        WeaponProfile? capturedWeapons = null)
    {
        var player = session.Player;
        if (consumeCorpse && !corpse.CorpseConsumed)
        {
            corpse.CorpseConsumed = true;
            // A shattered one is removed by its kill (ShatterCorpseLocked, SendShatter).
            if (!corpse.Ailments.Shattered)
            {
                player.Area.Monsters.Remove(corpseId);
                session.WorldRecords(corpseId, () => [InstanceProtocol.RemoveObject(corpseId)],
                    $"{skill} consumes corpse", remove: true);
            }
        }
        var packet = resolveHit(basis);
        var ownerStats = source?.Caster ?? playerStats;
        int Get(uint key) => ActorScale.Add(key, ownerStats.GetValueOrDefault(key),
            source?.Skill.GetValueOrDefault(key) ?? 0);
        var rolls = CorpseExplosionRolls(ownerStats);
        if (source is not null) rolls = rolls.ForSkill(source.Skill.GetValueOrDefault, spell: false,
            elementalSkill: IsElementalSkill(player, source.Effect));
        var conversionUse = conversion ?? DamageStats.Conversion(ownerStats, Stats, attack: null);
        var blind = BlindHitInput.CaptureSecondary(ownerStats, source?.Skill);
        bool canPoison = CanPoisonWithSecondaryExplosion(Get);
        var rng = AreaRng(player);
        bool lowestElemental = Get(Stat.ElementalDamageResistedByLowestElementalResistance) != 0;
        int witherElementalPerStack = Get(Stat.EnemiesWitheredByYouTakePlusPctIncreasedElementalDamageFromYourHits);
        bool hitOwned = source?.PlayerOwned ?? playerOwned;
        var weapons = capturedWeapons ?? WeaponProfileFor(player, activeSet: true);
        int baseCritMultiplier = CriticalHitMultiplier(DamageModel.BaseCriticalStrikeMultiplier
            + GlobalCriticalMultiplierBonus(weapons, Get), ownerStats, source?.Skill);
        MonsterPoisons.Settings? poisonBase = null;
        MonsterIgnites.Settings? igniteBase = null;
        var poacherType = AddedDamageTarget(Get) ?? DamageType.Physical;
        foreach (var (id, enemy) in player.Area.MonstersNear(at, radius, now))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.NonTargetable || Dist(at, enemy.Walk.Position(now)) > radius)
                continue;
            var added = PoachersAddedPhysical(enemy, now);
            var rawBasis = added.IsZero ? basis : basis.Add(poacherType, added.Normalized.NonNegative);
            var contact = added.IsZero ? packet : resolveHit(rawBasis);
            bool critical = RollSecondaryExplosionCritical(player, id, enemy, ownerStats, source?.Skill,
                baseCriticalChance, now, capturedWeapons: weapons);
            if (source is not null)
            {
                int hypothermia = source.Skill.GetValueOrDefault(Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal);
                if (hypothermia != 0 && enemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
                    contact = contact.Scale(Math.Max(0, 1 + hypothermia / 100.0));
            }
            contact = RollSecondaryExplosionDamage(rolls, contact, enemy, critical, now, rng, ownerStats, source?.Skill);
            bool invert = rolls.InvertsResistance(rng);
            if (playerOwned) contact = GameEvents.WithOutgoingDamage(player, playerStats, enemy, contact);
            var resisted = MitigateMonsterHit(enemy, contact, now, PenetrationAgainst(player, id, now, penetration),
                cannotPenetrate, lowestElemental, invertElemental: invert);
            int witheredElemental = WitheredElementalHitTaken(enemy, player.Id, now, witherElementalPerStack);
            uint lifeBefore = enemy.Life;
            int damage = MonsterTakesMitigated(enemy, resisted, false, now, random: rng,
                additionalElementalTakenPct: witheredElemental, secondary: true);
            int criticalMultiplier = 100;
            if (critical)
            {
                criticalMultiplier = CriticalMultiplierOn(enemy, baseCritMultiplier, now, ownerStats, source?.Skill, player);
                damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
            }
            var taken = new HitTakenRules(0, witheredElemental, false, Secondary: true);
            int chaosDamage = MonsterHitChaosDamage(enemy, resisted, false, now, damage, taken);
            bool resonance = source is { PlayerOwned: true, SkillId: not null }
                && (ElementalResonance.Supports(source.Skill) || UnholyResonance.Supports(source.Skill));
            uint shieldBefore = resonance ? MonsterEnergyShieldOf(enemy).Current : 0;
            void LeechFromHit() => LeechOnHitTargetLocked(player, enemy,
                MonsterTakenComponents(enemy, resisted, spell: false, now, taken), damage, leech!, id, critical: critical);
            var targetCull = cull
                ?? Cull.Of(hitOwned ? ownerStats : null, source?.Skill, critical, spell: false, weaponHit: false)
                    with { OnlyKillsFrozen = ownerStats.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0 };
            // Before the hit is applied: its stun can give it Culling Strike.
            var stun = SecondaryExplosionStun(player, source?.Effect ?? -1, enemy, damage, resisted, critical,
                ownerStats, source?.Skill, hitOwned);
            if (hitOwned) targetCull = StunCullsLocked(ref stun, targetCull, enemy, ownerStats, source?.Skill, now, rng);
            if (ApplyTypedMonsterHitLocked(player, enemy, damage, chaosDamage,
                allyAt: at, cull: targetCull, critical: critical, onAccepted: leech is null ? null : LeechFromHit,
                playerStats: hitOwned ? ownerStats : null, breakdown: resisted) is not { } hit)
                continue;
            ushort stunMs = 0;
            MonsterIgnites.Settings targetIgnite = default;
            if (damage > 0)
            {
                if (source is not null)
                {
                    if (resonance && (hit.Life < lifeBefore || MonsterEnergyShieldOf(enemy).Current < shieldBefore))
                        RecordResonanceHitLocked(player, enemy, source.Skill, contact, now);
                    if (source.PlayerOwned && source.SkillId is { } skillId)
                        CrueltyOnHitLocked(player, skillId, damage, lifeBefore, enemy.MaxLife, source.Skill, now);
                }
                // A killing hit inflicts its ailments too (AilmentsOnHitLocked handles the corpse).
                var poison = default(MonsterPoisons.Settings);
                if (canPoison)
                {
                    poison = added.IsZero
                        ? poisonBase ??= SecondaryExplosionPoison(player, basis, conversionUse, Get)
                        : SecondaryExplosionPoison(player, rawBasis, conversionUse, Get);
                    if (ailmentMore != 1) poison = poison.ScaleDamage(ailmentMore);
                }
                targetIgnite = ignite.Seconds > 0 ? ignite
                    : added.IsZero
                        ? igniteBase ??= SecondaryExplosionIgniteSettings(player, basis, conversionUse, Get,
                            ownerStats, source?.Skill)
                        : SecondaryExplosionIgniteSettings(player, rawBasis, conversionUse, Get,
                            ownerStats, source?.Skill);
                if (ignite.Seconds <= 0 && ailmentMore != 1 && targetIgnite.Seconds > 0)
                    targetIgnite = targetIgnite.ScaleDamage(ailmentMore);
                ApplySecondaryExplosionOnHitLocked(player, id, enemy, resisted, critical, criticalMultiplier,
                    ownerStats, source?.Skill, -1, hitOwned, at, now, rng, poison, blind,
                    playerHit: hitOwned, playerAilmentOwned: hitOwned);
                stunMs = RollActionHitRecoveryLocked(player, id, enemy, stun, now, rng);
                if (enemy.NativeKnockbackPending is not null || stunMs > 0 || hit.Life == 0)
                {
                    var targetAt = enemy.Walk.Position(now);
                    ushort flags = (ushort)(MonsterHitFlags(blocked: false, critical: critical)
                        | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0)
                        | (hit.Life == 0 ? InstanceProtocol.ActionHitKillingBlow : 0));
                    byte kind = 3, angle = HitAngle(targetAt.X - at.X, targetAt.Y - at.Y);
                    ushort speed = 0, distance = 0;
                    if (enemy.NativeKnockbackPending is not null)
                        ConsumeNativeKnockbackLocked(enemy, ref flags, ref kind, ref angle, out speed, out distance);
                    session.World(player.Id, InstanceProtocol.ActionHit(player.Id, (ushort)(stunMs > 0 ? 0xfffe : 0xffff), id,
                        flags: flags, kind: kind, code: HitCode(resisted), angle: angle, u34: stunMs, u3c: speed, u3e: distance));
                }
            }
            if (hit.StageStarts) CommitBossStage(player, id, enemy, now);
            if (hit.Life == 0) SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
            session.World(id, InstanceProtocol.LifeUpdate(id, hit.Life),
                $"{skill} corpse explosion target=0x{id:x} damage={damage} life={hit.Life}/{enemy.MaxLife}");
            if (damage > 0 && targetIgnite.Seconds > 0)
                SecondaryExplosionIgnite(player, id, enemy, targetIgnite, contact, critical, now,
                    ownerStats, source?.Skill, hitOwned);
            if (hit.Life == 0) CommitProjectileKill(session, id, enemy, session.Runtime.Now, rng, playerKill: hitOwned,
                skillStats: hitOwned ? source?.Skill : null);
            if (enemy.ThresholdReached) session.Enqueue(() => QuestThreshold(player, id, enemy));
        }
    }

    /// <summary>An on-kill explosion's fixed radius in cells, from the official 3.29.3b client (2026-11-05: a kill
    /// exploded monsters 22.85 and 24.35 cells away). The native radius does not follow the character's increased area
    /// of effect; scaling our 25 by a 85% AoE build produced 37 cells and hit roughly twice the native crowd, which
    /// flooded kills, loot and packets and stalled the input handlers.</summary>
    public const int KillExplosionRadius = 25;
    /// <summary>Hinekora, Death's Fury's explosion "has a significantly larger radius" than the others (poewiki), with no
    /// number given: this one is chosen by eye, not measured.</summary>
    public const int HinekoraExplosionRadius = 35;

    /// <summary>The explosion's art: the server effect's MiscAnimated row 2877, `HolyExplosion` (official 3.29.3b,
    /// 2026-11-05). It plays for about two seconds at the corpse.</summary>
    public const string KillExplosionAo = "Metadata/Effects/Spells/holy_explode/holy_explode.ao";
    public const string LightningExplosionAo = "Metadata/Effects/Spells/lightning_explode_02/lightning_explode.ao";
    /// <summary>How long each explosion art plays, read from the client's own rig for it: the .ao's single animation
    /// (`explode`, once), which is what the client plays on the EffectObject. HolyExplosion's
    /// `Art/Models/Effects/holy_explode/holy_explode.amd` is 2000 ms, and so is ChaosExplode's
    /// `Art/Models/Effects/chaos_explode/chaos_explode.amd`: the two share a length, but each keeps its own entry, so an
    /// art that plays for a different time cannot inherit the other's. A value is the object's lifetime: removing it
    /// earlier cuts the clip, later leaves it hanging at the corpse.</summary>
    static readonly Dictionary<string, int> KillExplosionArtMs = new(StringComparer.OrdinalIgnoreCase)
    {
        [KillExplosionAo] = 2000,
        [LightningExplosionAo] = 2000,
        [ChaosExplosionAo] = 2000,
        [ColdExplosionAo] = 1500, // a 1000 ms clip; Frost Bomb also keeps it a second and a half
        [HinekoraExplosionAo] = 4300, // Art/Models/Effects/detonate_dead_v2/rig.amd
        [HinekoraShockwaveAo] = 1000, // the ring, a 500 ms clip; Detonate Dead also keeps it for a second
    };

    /// <summary>That art's clip length, for an art the table does not know (two seconds, the length of the blasts it
    /// holds).</summary>
    static int ArtMs(string art) => KillExplosionArtMs.GetValueOrDefault(art, 2000);
    /// <summary>The chaos explosion the shrine stat uses instead: MiscAnimated 555/757/4312/6125
    /// `Metadata/Effects/Spells/chaos_explode/chaos_explode.ao`, the client's own chaos blast (the purple one).</summary>
    public const string ChaosExplosionAo = "Metadata/Effects/Spells/chaos_explode/chaos_explode.ao";
    /// <summary>Hinekora, Death's Fury's explosion: DetonateDead2Blast (MiscAnimated 1759), the client's fiery corpse
    /// explosion with its own blast and gore sounds, burning gibs and screen shake. Matches a recording of the
    /// official game (2026-11-23).</summary>
    public const string HinekoraExplosionAo = "Metadata/Effects/Spells/detonate_dead_v2/blast.ao";
    /// <summary>The blast's fire ring, drawn at the explosion's radius: DetonateDead2BlastScalable (MiscAnimated 1761).</summary>
    public const string HinekoraShockwaveAo = "Metadata/Effects/Spells/detonate_dead_v2/blast_scalable.ao";
    /// <summary>The cold explosion: FrostBombExplosion (MiscAnimated 675), Frost Bomb's blast with its own ring and sound.
    /// The client has no on-kill cold art of its own as it has for lightning (MonsterExplodeOnDeathLightning).</summary>
    public const string ColdExplosionAo = "Metadata/Effects/Spells/frost_bomb/ice_discharge.ao";
    /// <summary>Hinekora, Death's Fury's damage as a percentage of the exploding enemy's maximum life (stat_descriptions).</summary>
    public const int HinekoraFirePercent = 250;

    /// <summary>"Enemies you Kill Explode, dealing X% of their Life as Physical Damage" (the Crusader body-armour
    /// prefix and the synthesis implicit). Every hostile living monster within the radius of the corpse takes X% of the
    /// dead monster's maximum life as physical damage, mitigated by its own resistances. The stat text and the wiki's
    /// Explode page make it secondary area damage based on the killed monster's maximum life: global, type, and area
    /// damage modifiers and conversion scale it, while attack/spell modifiers and added damage do not, and the radius
    /// stays fixed. The corpse is consumed at once (the official client removes it 0-6 ms after the death), and a kill
    /// by the explosion is the player's and can trigger another explosion.</summary>
    internal static bool MayExplodeOnKill(Player player, SpawnedMonster? corpse = null,
        KillEquipmentSnapshot? equipment = null, IReadOnlyDictionary<uint, int>? stats = null,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (corpse is { HitFireExplosionPercent: > 0 } || equipment is { Any: true }
            || corpse is not null && AttackKillExplosions.TryGetValue(corpse, out _)
            || (skillStats?.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsRandomElementOnKillingBlowChancePct) ?? 0) > 0)
            return true;
        stats ??= PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.EnemiesExplodeForPctLifeAsPhysicalDamage) > 0
            || stats.GetValueOrDefault(Stat.BleedingEnemiesExplodeForPctLifeAsPhysicalDamage) > 0
            || stats.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.ExplodeEnemiesFor25PctLifeAsChaosOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsRandomElementOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsFireOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.ExplodeEnemiesFor500PctLifeAsFireOnKillPctChance) > 0
            || stats.GetValueOrDefault(Stat.ShockedEnemiesExplodeForPctLifeAsLightningDamage) > 0
            || stats.GetValueOrDefault(Stat.IgnitedEnemiesExplodeForPctLifeAsFireDamage) > 0
            || stats.GetValueOrDefault(Stat.ExplodeBurningEnemiesFor10PctLifeAsFireOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.EnemiesTauntedByWarcryExplodeOnDeathPctChanceDealing8PctLifeAsChaosDamage) > 0)
            return true;
        if (equipment is not null) return false;
        return stats.GetValueOrDefault(CursedCorpseBlast) > 0
            || stats.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePctWhileUsingPride) > 0
            || stats.GetValueOrDefault(Stat.BannerAffectedEnemiesExplodeFor10PctLifeAsPhysicalOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.ExplodeCursedEnemiesFor25PctLifeAsChaosOnKillChancePct) > 0
            || stats.GetValueOrDefault(Stat.EnemiesKilledOnFungalGroundExplodeFor10PctChaosDamagePctChance) > 0
            || stats.GetValueOrDefault(Stat.ExplodingToadTriggerPctChanceFromUnique) > 0;
    }

    // ActiveSkills[1923] is a separate triggered skill, not a modifier to the corpse explosion.
    internal static (int X, int Y) ExplosiveToadAim(Player player, (int X, int Y) origin, double now)
    {
        var aim = origin;
        double nearest = Slayer.NearbyRadius;
        uint best = uint.MaxValue;
        foreach (var (id, enemy) in player.Area.MonstersNear(origin, Slayer.NearbyRadius, now))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.WorldHidden || enemy.NonTargetable) continue;
            var at = enemy.Walk.Position(now);
            double distance = Dist(origin, at);
            if (distance < nearest || distance == nearest && id < best)
                (nearest, best, aim) = (distance, id, at);
        }
        return aim;
    }

    static void TriggerExplosiveToad(Player player, uint id, SpawnedMonster corpse, (int X, int Y) origin,
        double now, IReadOnlyDictionary<uint, int> stats)
    {
        var skills = SkillsFor(player);
        int effect = skills.EffectRow("BloodShrineUniqueTriggeredExplodingToad");
        if (effect < 0) return;
        var plan = new SingleUseCooldown(skills.CooldownMs(effect, 1), stats.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct),
            skills.CooldownUses(effect, 1));
        plan = WithAreaCooldown(player, plan, stats);
        var state = UniqueKeystoneStateOf(player);
        if (!(state.ToadCooldown ??= new(now, plan.RecoveryRate)).TryUse(now, plan)) return;
        var aim = ExplosiveToadAim(player, origin, now);
        var weapons = WeaponProfileFor(player, activeSet: true);
        var own = skills.EffectStats(effect, 1).ToDictionary(pair => pair.Item1, pair => pair.Item2);
        int radius = SkillRadius(player, own, spell: false, effect);
        double raw = (corpse.MaxLifeWithoutParty ?? corpse.MaxLife) * .4;
        var session = ProjectilesFor(player);
        var area = player.Area;
        // Use the effect's action time pending a measured leap duration.
        long delay = GameServer.Core.Projectiles.ProjectileRuntime.Time(skills.CastMs(effect) / 1000d);
        session.ScheduleContact(session.Runtime.Now + delay,
            () => player.PlayerLife > 0 && !player.LeavingArea && ReferenceEquals(player.Area, area), () =>
            {
                double at = ProjectileWorldTime(player);
                var conversion = DamageStats.Conversion(stats, Stats, attack: null);
                var damage = new WarcryCorpseDamage(stats.GetValueOrDefault, conversion, null, reusePhysicalOrigin: false);
                var basis = damage.Raw(DamageType.Chaos, new DamageRange(raw, raw));
                ReleaseSkillCorpseExplosion(session, id, corpse, aim, at, radius, basis,
                    damage.Resolve, stats, Penetration.Of(stats, Stats, attack: false), stats.GetValueOrDefault(Stat.CannotPenetrateOrIgnoreElementalResistances),
                    "Explosive Toad", source: new(effect, stats, own, true),
                    leech: SecondaryHitLeechSources(stats, own), consumeCorpse: false, conversion: conversion,
                    capturedWeapons: weapons);
                if (TakeExplosionArt(player, at))
                    QueueUtilityEffect(player, aim, ChaosExplosionAo, ArtMs(ChaosExplosionAo) / 1000d, "Explosive Toad",
                        scale: AreaArtScale(radius, ChaosExplosionAo));
            });
    }

    public static async Task<bool> ExplodeOnKill(Player player, uint corpseId, SpawnedMonster corpse, (int X, int Y) at,
        KillEquipmentSnapshot? equipment = null, IReadOnlyDictionary<uint, int>? skillStats = null, bool totemOnly = false)
    {
        var playerStats = PlayerStatValues(player);
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        double now = AreaTime(player);
        var rng = AreaRng(player);

        int hinekoraChance = Get(Stat.ExplodeEnemiesFor500PctLifeAsFireOnKillPctChance);
        bool hinekoraProc = hinekoraChance > 0 && rng.Next(100) < hinekoraChance;

        long percent = 0;
        int chaosPercent = 0;
        int inpulsaPercent = 0;
        DamageType? element = null;
        DamageType? annihilationElement = null;
        bool bleeding = false;
        // The stat's id says 500%, but the 3.29 client describes it as "dealing 250% of their maximum Life as Fire Damage".
        long totalFirePercent = hinekoraProc ? HinekoraFirePercent : 0L;
        long hinekoraPercent = totalFirePercent;
        int berekFirePercent = 0;

        if (!totemOnly)
        {
            int generic = Get(Stat.EnemiesExplodeForPctLifeAsPhysicalDamage);
            int bleedingPercent = Get(Stat.BleedingEnemiesExplodeForPctLifeAsPhysicalDamage);
            // The killing bleed tick clears the list before the death runs (MonsterIgnites.Clear keeps DiedBurning for this).
            bleeding = corpse.Bleeds.Burning || corpse.Bleeds.DiedBurning;
            // A bleeding kill has both explosion modifiers; their percentages add (the generic one and the bleeding one
            // are separate sources on the same kill).
            var captured = equipment ?? CaptureKillEquipment(player, corpse, at, now, playerStats);
            percent = (long)generic + (bleeding ? bleedingPercent : 0) + captured.CursedCorpsePhysicalPct;
            long physicalChance = (long)Get(Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePct)
                + captured.PrideChance + captured.BannerPhysicalChance;
            long chaosChance = (long)Get(Stat.ExplodeEnemiesFor25PctLifeAsChaosOnKillChancePct) + captured.CursedVictimChaosChance;
            if (AttackKillExplosions.TryGetValue(corpse, out var attack))
            {
                physicalChance += attack.PhysicalChance;
                chaosChance += attack.WandChaosChance;
                AttackKillExplosions.Remove(corpse);
            }
            if (physicalChance > 0 && rng.Next(100) is var explosionRoll && explosionRoll < physicalChance)
            {
                percent += 10;
                if (explosionRoll < Get(Stat.ExplodeEnemiesFor10PctLifeAsPhysicalOnKillChancePct))
                    ChestExplosions.AddOrUpdate(corpse, new());
            }
            // Quarter-life chaos sources share the same roll and damage; Al Dhih and Sporeguard add 8% / 10% chaos.
            int warcryTauntChance = WasWarcryTaunted(corpse, player.Id, now)
                ? Get(Stat.EnemiesTauntedByWarcryExplodeOnDeathPctChanceDealing8PctLifeAsChaosDamage) : 0;
            bool warcryTauntChaos = warcryTauntChance > 0 && rng.Next(100) < warcryTauntChance;
            int fungalChaosPercent = captured.FungalChaosChance > 0 && rng.Next(100) < captured.FungalChaosChance ? 10 : 0;
            chaosPercent = (chaosChance > 0 && rng.Next(100) < chaosChance ? 25 : 0)
                + (warcryTauntChaos ? 8 : 0) + fungalChaosPercent;
            // Oriath's End: "(20-30)% chance for Enemies you Kill during Effect to Explode, dealing 10% of their maximum
            // Life as Damage of a Random Element" (the flask's local stat becomes this one while it runs, UtilityFlasks).
            // K'Tash's Magnificence (Demonic Power): 40% chance for killed enemies to explode for 10% of life as fire.
            // Roll Oriath's End and 10% Fire independently so having both can trigger both explosions on the same kill.
            int elementalChance = Get(Stat.ExplodeEnemiesFor10PctLifeAsRandomElementOnKillChancePct);
            int fireChance = Get(Stat.ExplodeEnemiesFor10PctLifeAsFireOnKillChancePct);
            element = elementalChance > 0 && rng.Next(100) < elementalChance
                ? (DamageType)rng.Next((int)DamageType.Lightning, (int)DamageType.Fire + 1)
                : null;
            // Annihilation Support: reads only from the killing skill's own stats, never global character stats.
            int annihilationChance = skillStats?.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsRandomElementOnKillingBlowChancePct) ?? 0;
            annihilationElement = annihilationChance > 0 && rng.Next(100) < annihilationChance
                ? (DamageType)rng.Next((int)DamageType.Lightning, (int)DamageType.Fire + 1)
                : null;
            bool fireTen = fireChance > 0 && rng.Next(100) < fireChance;
            // Fire Mastery (Fire3): burning enemies you kill have a chance to explode for 10% of their maximum Life as Fire Damage.
            bool burning = corpse.Ignites.Burning || corpse.Ignites.DiedBurning || BurningTarget(player, corpse, now);
            int burningChance = burning ? Get(Stat.ExplodeBurningEnemiesFor10PctLifeAsFireOnKillChancePct) : 0;
            bool burningFireProc = burningChance > 0 && rng.Next(100) < burningChance;
            // Inpulsa's Broken Heart: shocked enemies you kill explode for X% of their maximum Life as Lightning Damage (cannot shock).
            bool shocked = corpse.ShockedAtDeath ?? corpse.Ailments.ShockedAtDeath(now);
            inpulsaPercent = shocked ? Get(Stat.ShockedEnemiesExplodeForPctLifeAsLightningDamage) : 0;
            // Foulborn Berek's Respite: ignited enemies you kill explode for X% of their Life as Fire Damage (cannot ignite).
            berekFirePercent = corpse.Ignites.DiedBurning || corpse.Ignites.BurningAt(now)
                ? Math.Max(0, Get(Stat.IgnitedEnemiesExplodeForPctLifeAsFireDamage)) : 0;
            totalFirePercent += berekFirePercent;
            int fireOnHit = corpse.HitFireExplosionPercent;
            corpse.HitFireExplosionPercent = 0;
            int toadChance = Get(Stat.ExplodingToadTriggerPctChanceFromUnique);
            if (toadChance > 0 && rng.Next(100) < toadChance)
                TriggerExplosiveToad(player, corpseId, corpse, at, now, playerStats);
            totalFirePercent += (fireTen ? 10L : 0L) + (burningFireProc ? 10L : 0L) + fireOnHit;
        }
        if (percent <= 0 && chaosPercent <= 0 && inpulsaPercent <= 0 && element is null
            && annihilationElement is null && totalFirePercent <= 0)
            return false;
        var conversion = DamageStats.Conversion(playerStats, Stats, attack: null);
        // Resolve mitigation and on-hit effects independently, even when conversion yields the same type.
        // Preserve per-source ailment prohibitions (Inpulsa cannot shock, Foulborn Berek's Respite cannot ignite).
        var explosions = new List<(DamagePacket Hit, DamagePacket Basis, double Radius, bool NeverShock, bool NeverIgnite)>(8);
        void AddExplosion(DamageType kind, long pct, double reach = KillExplosionRadius,
            bool neverShock = false, bool neverIgnite = false)
        {
            if (pct <= 0) return;
            double raw = corpse.MaxLife * (double)pct / 100;
            explosions.Add((ApplyRoilingTempest(SecondaryKillExplosionPacket(corpse.MaxLife, kind, pct, playerStats, conversion), Get),
                DamagePacket.Of(kind, raw, raw), reach, neverShock, neverIgnite));
        }
        long otherFirePercent = totalFirePercent - (hinekoraProc ? hinekoraPercent : 0) - berekFirePercent;
        AddExplosion(DamageType.Physical, percent);
        AddExplosion(DamageType.Chaos, chaosPercent);
        AddExplosion(DamageType.Lightning, inpulsaPercent, neverShock: true);
        if (element is { } oriathElement) AddExplosion(oriathElement, 10);
        if (annihilationElement is { } annElement) AddExplosion(annElement, 10);
        AddExplosion(DamageType.Fire, otherFirePercent);
        AddExplosion(DamageType.Fire, berekFirePercent, neverIgnite: true);
        if (hinekoraProc) AddExplosion(DamageType.Fire, hinekoraPercent, HinekoraExplosionRadius);
        var hitRolls = CorpseExplosionRolls(playerStats);
        var leech = SecondaryHitLeechSources(playerStats);
        var blind = BlindHitInput.CaptureSecondary(playerStats);
        bool canPoison = CanPoisonWithSecondaryExplosion(Get);
        var cachedPoisons = canPoison ? new MonsterPoisons.Settings?[explosions.Count] : null;
        var cachedIgnites = new MonsterIgnites.Settings?[explosions.Count];
        var penetration = Penetration.Of(playerStats, Stats, attack: false);
        int cannotPenetrate = Get(Stat.CannotPenetrateOrIgnoreElementalResistances);
        bool lowestResist = Get(Stat.ElementalDamageResistedByLowestElementalResistance) != 0;
        int witherElementalPerStack = Get(Stat.EnemiesWitheredByYouTakePlusPctIncreasedElementalDamageFromYourHits);
        bool playerOwned = !totemOnly;
        var weapons = WeaponProfileFor(player, activeSet: true);
        int baseCritMultiplier = CriticalHitMultiplier(DamageModel.BaseCriticalStrikeMultiplier
            + GlobalCriticalMultiplierBonus(weapons, Get), playerStats, null);
        long basePhysical = percent > 0 ? (long)Math.Clamp(corpse.MaxLife * (long)percent / 100, 0, int.MaxValue) : 0;
        long baseChaos = chaosPercent > 0 ? (long)Math.Clamp(corpse.MaxLife * (long)chaosPercent / 100, 0, int.MaxValue) : 0;
        long baseLightning = inpulsaPercent > 0 ? (long)Math.Clamp(corpse.MaxLife * (long)inpulsaPercent / 100, 0, int.MaxValue) : 0;
        long baseElemental = (element is null ? 0 : Math.Clamp((long)corpse.MaxLife / 10, 0, int.MaxValue))
            + (annihilationElement is null ? 0 : Math.Clamp((long)corpse.MaxLife / 10, 0, int.MaxValue));
        long baseFire = totalFirePercent > 0 ? (long)Math.Clamp((long)corpse.MaxLife * totalFirePercent / 100, 0, int.MaxValue) : 0;
        long amount = basePhysical + baseChaos + baseLightning + baseElemental + baseFire;
        string type = string.Join(" and ", new[] { percent > 0 ? "physical" : null, chaosPercent > 0 ? "chaos" : null,
            inpulsaPercent > 0 ? "lightning" : null, element is { } t ? t.ToString().ToLowerInvariant() : null,
            annihilationElement is { } at2 ? at2.ToString().ToLowerInvariant() : null,
            totalFirePercent > 0 ? "fire" : null }.Where(x => x is not null).Distinct());
        int radius = hinekoraProc ? HinekoraExplosionRadius : KillExplosionRadius;
        var hits = new List<(uint Id, SpawnedMonster M, MonsterHit Hit)>();
        List<(uint Id, byte[] ActionHit)>? actionHits = null;
        uint effect;
        bool showArt;
        bool removeCorpse;
        var poacherType = AddedDamageTarget(Get) ?? DamageType.Physical;
        // A hit can remove or replace a later victim. Snapshot the nearby identities in table order before the first hit.
        foreach (var (id, m) in player.Area.MonstersNear(at, radius, now).ToArray())
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.NonTargetable || ReferenceEquals(m, corpse)) continue;
            double distance = Dist(m.Walk.Position(now), at);
            if (distance > radius) continue;
            for (int i = 0; i < explosions.Count; i++)
            {
                var entry = explosions[i];
                if (distance > entry.Radius) continue;
                var added = PoachersAddedPhysical(m, now);
                var rawBasis = added.IsZero ? entry.Basis : entry.Basis.Add(poacherType, added.Normalized.NonNegative);
                var contact = added.IsZero
                    ? entry.Hit
                    : ApplyRoilingTempest(PlayerHitDamage.Resolve(rawBasis, Get, conversion,
                        spell: false, area: true, secondary: true), Get);
                IReadOnlyDictionary<uint, int>? entrySkillStats = entry.NeverShock ? NeverShockSkillStats
                    : entry.NeverIgnite ? NeverIgniteSkillStats : null;
                bool critical = RollSecondaryExplosionCritical(player, id, m, playerStats, entrySkillStats,
                    baseChancePermyriad: 0, now, capturedWeapons: weapons);
                contact = RollSecondaryExplosionDamage(hitRolls, contact, m, critical, now, rng, playerStats, entrySkillStats);
                bool invert = hitRolls.InvertsResistance(rng);
                if (playerOwned) contact = GameEvents.WithOutgoingDamage(player, playerStats, m, contact);
                var mitigated = MitigateMonsterHit(m, contact, now, PenetrationAgainst(player, id, now, penetration),
                    cannotPenetrate, lowestResist, invertElemental: invert);
                int witheredElemental = WitheredElementalHitTaken(m, player.Id, now, witherElementalPerStack);
                int damage = MonsterTakesMitigated(m, mitigated, false, now, random: rng,
                    additionalElementalTakenPct: witheredElemental, secondary: true);
                int criticalMultiplier = 100;
                if (critical)
                {
                    criticalMultiplier = CriticalMultiplierOn(m, baseCritMultiplier, now, playerStats, entrySkillStats, player);
                    damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
                }
                var taken = new HitTakenRules(0, witheredElemental, false, Secondary: true);
                int bypass = MonsterHitChaosDamage(m, mitigated, false, now, damage, taken);
                void LeechFromExplosion() => LeechOnHitTargetLocked(player, m,
                    MonsterTakenComponents(m, mitigated, spell: false, now, taken), damage, leech!, id, critical: critical);
                var targetCull = Cull.Of(playerOwned ? playerStats : null, null, critical, spell: false, weaponHit: false);
                var stun = SecondaryExplosionStun(player, -1, m, damage, mitigated, critical, playerStats, entrySkillStats, playerOwned);
                if (playerOwned) targetCull = StunCullsLocked(ref stun, targetCull, m, playerStats, entrySkillStats, now, rng);
                if (ApplyTypedMonsterHitLocked(player, m, damage, bypass, allyAt: at,
                    playerStats: playerOwned ? playerStats : null, cull: targetCull, critical: critical,
                    onAccepted: playerOwned && leech is not null ? LeechFromExplosion : null, breakdown: mitigated) is not { } hit) continue;
                if (totemOnly && hit.Life == 0) TotemKillLocked(m, hit.Life);
                if (damage > 0)
                {
                    if (playerOwned)
                    {
                        GainConvergenceOnHitLocked(player, m, now, playerStats);
                        ReservationHitLocked(player, m);
                    }
                    var poison = default(MonsterPoisons.Settings);
                    if (canPoison)
                        poison = added.IsZero
                            ? (cachedPoisons![i] ??= SecondaryExplosionPoison(player, entry.Basis, conversion, Get))
                            : SecondaryExplosionPoison(player, rawBasis, conversion, Get);
                    MonsterIgnites.Settings targetIgnite = default;
                    if (!entry.NeverIgnite)
                        targetIgnite = added.IsZero
                            ? (cachedIgnites[i] ??= SecondaryExplosionIgniteSettings(player, entry.Basis, conversion, Get,
                                playerStats, entrySkillStats))
                            : SecondaryExplosionIgniteSettings(player, rawBasis, conversion, Get,
                                playerStats, entrySkillStats);
                    ApplySecondaryExplosionOnHitLocked(player, id, m, mitigated, critical, criticalMultiplier,
                        playerStats, entrySkillStats, sourceEffect: -1, playerOwned, at, now, rng, poison, blind,
                        playerHit: playerOwned, playerAilmentOwned: playerOwned);
                    ushort stunMs = RollActionHitRecoveryLocked(player, id, m, stun, now, rng);
                    if (m.NativeKnockbackPending is not null || stunMs > 0)
                    {
                        var targetAt = m.Walk.Position(now);
                        ushort flags = (ushort)(MonsterHitFlags(blocked: false, critical: critical)
                            | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0)
                            | (hit.Life == 0 ? InstanceProtocol.ActionHitKillingBlow : 0));
                        byte kind = 3, angle = HitAngle(targetAt.X - at.X, targetAt.Y - at.Y);
                        ushort speed = 0, knockDistance = 0;
                        if (m.NativeKnockbackPending is not null)
                            ConsumeNativeKnockbackLocked(m, ref flags, ref kind, ref angle, out speed, out knockDistance);
                        (actionHits ??= []).Add((id, InstanceProtocol.ActionHit(player.Id,
                            (ushort)(stunMs > 0 ? 0xfffe : 0xffff), id, flags: flags, kind: kind,
                            code: HitCode(mitigated), angle: angle, u34: stunMs, u3c: speed, u3e: knockDistance)));
                    }
                    if (!entry.NeverIgnite && targetIgnite.Seconds > 0)
                        SecondaryExplosionIgnite(player, id, m, targetIgnite, contact, critical, now,
                            playerStats, entrySkillStats, playerOwned);
                }
                hits.Add((id, m, hit));
                if (hit.Life == 0 || hit.StageStarts) break;
            }
        }
        // A corpse that explodes shows the explosion whether or not anyone stood in it: the art is the corpse's
        // consumption, and skipping the empty ones left about 85 % of a pack's explosions invisible (live
        // 2026-11-17: 63 of 432). The burst cap stays only as a bound on a pathological chain.
        showArt = TakeExplosionArt(player, now);
        effect = showArt ? player.TakeObjectId() : 0;
        // The explosion consumes the killed monster: the native client removes its corpse at once (0x2bd), and a
        // warcry may not use a corpse that an explosion already took. When the killing blow already consumed it
        // (the Kitava Heart Eater tattoo) or shattered it (Shatter.cs), the corpse is off the client's list and this
        // is no second removal.
        removeCorpse = !corpse.CorpseConsumed && !corpse.Ailments.Shattered;
        corpse.CorpseConsumed = true;
        player.Area.Monsters.Remove(corpseId);
        // Per corpse and per monster hit: a pack kill wrote about 900 lines a second from inside the combat lock
        // (2026-11-17). Only under Game_TRACE=combat.
        if (ServerTrace.Combat)
            Console.WriteLine($"[gateway] {player.Connection.Remote} kill explosion{(bleeding ? " (bleeding)" : "")} 0x{corpseId:x} for {amount} {type.ToString().ToLowerInvariant()} within {radius} cells:" +
                $" {hits.Count} hit, {hits.Count(h => h.Hit.Life == 0)} killed" +
                (showArt ? "" : ", no art (burst budget)"));
        bool Deals(DamageType kind, long fixedPercent) => fixedPercent > 0 || element == kind || annihilationElement == kind;
        var effects = new List<(uint Id, string Art, byte[] Create)>();
        void AddEffect(uint effectId, string ao, float scale) => effects.Add((effectId, ao, InstanceEntities.CreateObject(effectId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(at.X, at.Y, ao) { Scale = scale }.Blob())));
        if (showArt)
        {
            bool first = true;
            foreach (var (ao, scale) in KillExplosionArt(
                fire: hinekoraProc || Deals(DamageType.Fire, totalFirePercent), fireRadius: radius,
                cold: Deals(DamageType.Cold, 0), lightning: Deals(DamageType.Lightning, inpulsaPercent),
                chaos: chaosPercent > 0, physical: percent > 0))
            {
                AddEffect(first ? effect : player.TakeObjectId(), ao, scale);
                first = false;
            }
        }
        var area = player.Area;
        var instance = player.Instance;
        int epoch = player.ProjectileEpoch;
        bool sent = false;
        try
        {
            sent = await SendKillExplosionBatch(player, effects, at, removeCorpse, corpseId, corpse.Label, hits, area, epoch, actionHits);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // One admission problem must not end the projectile session that queued this explosion.
            Console.WriteLine($"[gateway] {player.Connection.Remote} kill explosion send failed: {ServerLog.Describe(ex)}");
        }
        if (sent)
            foreach (var (effectId, ao, _) in effects)
                RemoveSharedEffectAfter(player, area, instance, epoch, effectId, ArtMs(ao) / 1000.0);
        if (removeCorpse) await SendRemainingMonsters(player);
        foreach (var (id, m, hit) in hits)
        {
            if (ServerTrace.Combat)
                Console.WriteLine($"[gateway] {player.Connection.Remote} 0x01b1 monster 0x{id:x} hit by the 0x{corpseId:x} kill explosion for {amount} {type.ToString().ToLowerInvariant()}, life {hit.Life}/{m.MaxLife}");
            if (hit.StageStarts) _ = RunBossStage(player, id, m);
            if (hit.Life == 0)
            {
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
                await MonsterKilled(player, id, m, byMinion: totemOnly);
            }
        }
        return removeCorpse;
    }

    /// <summary>The art of one corpse's explosions, one blast per damage type that went off: fire is Detonate Dead's blast
    /// with its ring (Hinekora, Death's Fury's, full size at the other explosions' radius), lightning the client's own
    /// on-kill art (Inpulsa's Broken Heart), cold Frost Bomb's blast, chaos and physical their own.</summary>
    internal static IEnumerable<(string Art, float Scale)> KillExplosionArt(bool fire, int fireRadius, bool cold, bool lightning,
        bool chaos, bool physical)
    {
        if (fire)
        {
            // The blast keeps its size against the radius: full size at the other explosions' one.
            yield return (HinekoraExplosionAo, (float)fireRadius / KillExplosionRadius);
            yield return (HinekoraShockwaveAo, AreaArtScale(fireRadius, HinekoraShockwaveAo));
        }
        if (cold) yield return (ColdExplosionAo, AreaArtScale(KillExplosionRadius, ColdExplosionAo));
        if (lightning) yield return (LightningExplosionAo, 1);
        if (chaos) yield return (ChaosExplosionAo, 1);
        if (physical) yield return (KillExplosionAo, 1);
    }

    static void ReleasePlacedAnnihilationLocked(Player player, uint corpseId, SpawnedMonster corpse,
        PlacedSkills.Placed placed, IReadOnlyDictionary<uint, int> caster, double now) =>
        ReleasePlacedAnnihilationLocked(player, corpseId, corpse, placed.Effect, placed.Own, caster, now);

    static void ReleasePlacedAnnihilationLocked(Player player, uint corpseId, SpawnedMonster corpse,
        int effect, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, double now)
    {
        if (corpse.CorpseConsumed || !corpse.Hostile) return;
        int chance = own.GetValueOrDefault(Stat.ExplodeEnemiesFor10PctLifeAsRandomElementOnKillingBlowChancePct);
        var rng = AreaRng(player);
        if (chance <= 0 || !GameServer.Core.World.RandomRolls.Chance(chance, 100, rng)) return;

        var element = (DamageType)rng.Next((int)DamageType.Lightning, (int)DamageType.Fire + 1);
        double raw = corpse.MaxLife / 10d;
        var at = corpse.Walk.Position(now);
        var conversion = DamageStats.Conversion(caster, Stats, attack: null);
        // The explosion is the device's secondary hit, so the owner's non-chaos restriction does not govern it.
        int Get(uint stat) => own.GetValueOrDefault(stat)
            + (stat == Stat.DealNoNonChaosDamage ? 0 : caster.GetValueOrDefault(stat));
        DamagePacket Resolve(DamagePacket basis) =>
            PlayerHitDamage.Resolve(basis, Get, conversion, spell: false, area: true, secondary: true);
        if (player.Connection.Connected && TakeExplosionArt(player, now))
            foreach (var (ao, scale) in KillExplosionArt(
                fire: element == DamageType.Fire, fireRadius: KillExplosionRadius,
                cold: element == DamageType.Cold, lightning: element == DamageType.Lightning,
                chaos: false, physical: false))
                QueueExplosionEffect(player, at, ao, "placed Annihilation explosion", scale);
        ReleaseSkillCorpseExplosion(ProjectilesFor(player), corpseId, corpse, at, now, KillExplosionRadius,
            DamagePacket.Of(element, raw, raw), Resolve, caster, Penetration.Of(caster, Stats, attack: false, own),
            Get(Stat.CannotPenetrateOrIgnoreElementalResistances), "Annihilation",
            source: new(effect, caster, own, PlayerOwned: false), playerOwned: false);
    }

    static void QueueExplosionEffect(Player player, (int X, int Y) at, string ao, string log, float scale = 1)
    {
        var area = player.Area;
        var instance = player.Instance;
        int epoch = player.ProjectileEpoch;
        uint effect = player.TakeObjectId();
        var art = new EffectObject(at.X, at.Y, ao) { Scale = scale };
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(effect,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), art.Blob()), log,
            WorldId: effect, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(effect), null, WorldId: effect));
        RemoveSharedEffectAfter(player, area, instance, epoch, effect, ArtMs(ao) / 1000d);
    }

    // Removes a shared area effect after its lifetime without leaking into a different area or leaving stale creates
    // in area.Objects if the caster disconnects or transitions while co-op peers remain or someone re-enters later.
    public static void RemoveSharedEffectAfter(Player player, GameArea area, InstanceState? instance, int epoch, uint effectId,
        double seconds) =>
        SendAfter(player, seconds, async () =>
        {
            try
            {
                if (!CurrentGameWork) return;
                if (!player.Closed && !player.LeavingArea && !player.Connection.WorldOutput.Closed
                    && player.ProjectileEpoch == epoch && ReferenceEquals(player.Area, area))
                {
                    try
                    {
                        await SendWorldRemoval(player, effectId, null);
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
                }
                if (instance is not null)
                {
                    Player? peer = null;
                    foreach (var candidate in instance.PlayersExcept(player.Id))
                    {
                        if (candidate.Closed || candidate.LeavingArea || candidate.Connection.WorldOutput.Closed
                            || !ReferenceEquals(candidate.Instance, instance) || !ReferenceEquals(candidate.Area, area))
                            continue;
                        peer = candidate;
                        if (InAreaFrame(candidate)) break;
                    }
                    if (peer is not null)
                    {
                        await SendWorldRemoval(peer, effectId, null);
                        return;
                    }
                }
                if (area.Owned)
                    area.Delta.RemoveSharedObject(effectId, InstanceProtocol.RemoveObject(effectId));
            }
            finally
            {
                area.Objects.RecordDirect(effectId, InstanceProtocol.RemoveObject(effectId), AreaDelta.Kind.Remove, player);
            }
        });

    // A curse explosion uses the killing minion's damage and area. Chain kills follow the same minion outcome path.
    static void ResolveCursedMinionKillLocked(Player player, uint corpseId, SpawnedMonster corpse,
        SpawnedMonster source, IReadOnlyDictionary<uint, int>? skill, double now, bool minion = true)
    {
        if (!corpse.CursedAtDeath || !corpse.Hostile || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || HardcoreProgressBlocked(player)) return;
        var ownerStats = CharacterPlayerStats(player);
        int chance = ownerStats.GetValueOrDefault(Stat.ExplodeCursedEnemiesFor25PctLifeAsChaosOnKillChancePct);
        var rng = AreaRng(player);
        if (!GameServer.Core.World.RandomRolls.Chance(chance, 100, rng)) return;

        double loyalFewMore = minion ? LoyalFewDamageDealt(player, ownerStats, now) : 1;
        double factor = MinionAreaDamageFactor(source, DamageType.Chaos, skill) * loyalFewMore;
        double radius = 22 * Math.Sqrt(Math.Max(0, 1 + source.Effects[Stat.BaseSkillAreaOfEffectPlusPct] / 100d));
        var pending = new Queue<(uint Id, SpawnedMonster Monster)>();
        pending.Enqueue((corpseId, corpse));
        while (pending.TryDequeue(out var entry))
        {
            var (id, dead) = entry;
            // A shattered one still explodes, though its kill has already removed it (ShatterCorpseLocked).
            bool shattered = dead.Ailments.Shattered && !player.Area.Monsters.ContainsKey(id);
            if (dead.CorpseConsumed || !shattered && !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), dead)) continue;
            var at = dead.Walk.Position(now);
            dead.CorpseConsumed = true;
            if (!shattered)
            {
                player.Area.Monsters.Remove(id);
                player.Minions.OutputQueue.Add(new([], "minion kill explosion removes corpse", WorldId: id, RemovesObject: true));
            }
            if (player.Connection.Connected && TakeExplosionArt(player, now))
                QueueExplosionEffect(player, at, ChaosExplosionAo, "minion chaos kill explosion");
            double raw = factor <= 0 ? 0 : dead.MaxLife * .25 * factor;
            var packet = DamagePacket.Of(DamageType.Chaos, raw, raw);
            foreach (var (targetId, target) in player.Area.MonstersNear(at, radius, now))
            {
                if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.NonTargetable
                    || Dist(target.Walk.Position(now), at) > radius) continue;
                var added = PoachersAddedPhysical(target, now);
                int physical = added.IsZero ? 0 : added.Scale(MinionAreaDamageFactor(source, DamageType.Physical, skill) * loyalFewMore).Roll(rng);
                var contact = packet.Add(DamageType.Physical, new(physical, physical));
                if (contact.IsZero) continue;
                var resisted = MitigateMonsterHit(target, contact, now);
                int damage = MonsterTakesMitigated(target, resisted, spell: false, now, additionalElementalTakenPct: 0, secondary: true);
                int chaosDamage = MonsterHitChaosDamage(target, resisted, spell: false, now, damage,
                    new HitTakenRules(0, 0, false, Secondary: true));
                if (damage <= 0 || ApplyTypedMonsterHitLocked(player, target, damage, chaosDamage, allyAt: at,
                    breakdown: resisted) is not { } hit) continue;
                if (hit.StageStarts)
                {
                    CommitBossStage(player, targetId, target, now);
                    hit = hit with { StageStarts = false };
                }
                CommitMinionHitLocked(player, targetId, target, hit, damage, now, "minion chaos kill explosion", secondary: true);
                if (hit.Life == 0 && target.CursedAtDeath && GameServer.Core.World.RandomRolls.Chance(chance, 100, rng))
                    pending.Enqueue((targetId, target));
            }
        }
    }

    // Mon'tregul's Grasp: "Enemies Killed by Zombies' Hits Explode, dealing 50% of their Life as Fire Damage".
    // Secondary fire area damage scaled by the killing zombie's modifiers/supports; does not chain.
    static void ResolveZombieKillExplosionLocked(Player player, uint corpseId, SpawnedMonster corpse,
        GolemState.Golem zombie, double now)
    {
        int percent = CharacterPlayerStats(player).GetValueOrDefault(Stat.ZombieExplodeOnKillPctFireDamageToDeal);
        ResolveOwnedKillExplosionLocked(player, corpseId, corpse, zombie.Monster, now, DamageType.Fire, percent,
            KillExplosionAo, "zombie fire kill explosion", MinionFireRadius(zombie, 22), zombie);
    }

    static void ResolveOwnedKillExplosionLocked(Player player, uint corpseId, SpawnedMonster corpse,
        SpawnedMonster source, double now, DamageType type, int percent, string art, string label, double radius,
        GolemState.Golem? fighter = null)
    {
        if (percent <= 0 || !corpse.Hostile || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || HardcoreProgressBlocked(player) || corpse.CorpseConsumed
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(corpseId), corpse)) return;
        var at = corpse.Walk.Position(now);
        corpse.CorpseConsumed = true;
        player.Area.Monsters.Remove(corpseId);
        player.Minions.OutputQueue.Add(new([], $"{label} removes corpse", WorldId: corpseId, RemovesObject: true));
        if (player.Connection.Connected && TakeExplosionArt(player, now))
            QueueExplosionEffect(player, at, art, label);
        var playerStats = CharacterPlayerStats(player);
        double factor = MinionAreaDamageFactor(source, type, fighter?.Own)
            * (fighter is null ? 1 : LoyalFewDamageDealt(player, playerStats, now));
        factor *= fighter is null ? MonsterFrenzyDamageFactor(source)
            : MinionNecromancerCorpseDamage(source.Effects) * (1 + 0.04 * MinionEffectiveCharges(fighter, playerStats, source.Effects.Stats, ChargeType.Frenzy));
        if (factor <= 0) return;
        double raw = corpse.MaxLife * (percent / 100d) * factor;
        var packet = DamagePacket.Of(type, raw, raw);
        var penetration = Penetration.Of(source.Effects.Stats, Stats, attack: false, fighter?.Own);
        int cannotPenetrate = source.Effects[Stat.CannotPenetrateOrIgnoreElementalResistances];
        foreach (var (targetId, target) in player.Area.MonstersNear(at, radius, now))
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.NonTargetable
                || Dist(target.Walk.Position(now), at) > radius + LivingCollision.Size(target)) continue;
            var mitigated = MitigateMonsterHit(target, packet, now, penetration, cannotPenetrateOrIgnore: cannotPenetrate);
            int damage = MonsterTakesMitigated(target, mitigated, spell: false, now, additionalElementalTakenPct: 0, secondary: true);
            if (damage <= 0 || ApplyTypedMonsterHitLocked(player, target, damage, 0, allyAt: at,
                cull: MinionIgniteKillRule(playerStats, target, now), singleType: type) is not { } hit) continue;
            if (hit.StageStarts)
            {
                CommitBossStage(player, targetId, target, now);
                hit = hit with { StageStarts = false };
            }
            CommitMinionHitLocked(player, targetId, target, hit, damage, now, label,
                source: source, skill: fighter?.Own, fighter: fighter, secondary: true);
        }
    }

    // A volley that kills a pack explodes every corpse at once; the previous 8 per 150 ms thinned the art out of
    // a normal chain and read as missing explosions. The queue no longer stalls per object, so the art can follow:
    // one fight peaked at 65 explosions in 150 ms and 86 art objects alive.
    const int ExplosionArtPerWindow = 64;
    const double ExplosionArtWindowSeconds = 0.15;

    static bool TakeExplosionArt(Player player, double now)
    {
        if (now - player.ExplosionArtWindow >= ExplosionArtWindowSeconds)
        {
            player.ExplosionArtWindow = now;
            player.ExplosionArtCount = 0;
        }
        if (player.ExplosionArtCount >= ExplosionArtPerWindow) return false;
        player.ExplosionArtCount++;
        return true;
    }

    // One gate turn for the effects' create/wake, the corpse removal and every life update. The client still reads
    // separate messages, but the server no longer waits behind four separate world sends for each corpse.
    static async Task<bool> SendKillExplosionBatch(Player player, IReadOnlyList<(uint Id, string Art, byte[] Create)> effects,
        (int X, int Y) at, bool removeCorpse, uint corpseId, string corpseLabel,
        IReadOnlyList<(uint Id, SpawnedMonster M, MonsterHit Hit)> hits, GameArea area, int epoch,
        IReadOnlyList<(uint Id, byte[] ActionHit)>? actionHits = null)
    {
        string corpseLog = $"0x02bd corpse 0x{corpseId:x} ({corpseLabel}) explodes";
        bool StillInArea() => !player.Closed && !player.LeavingArea && player.ProjectileEpoch == epoch
            && ReferenceEquals(player.Area, area);
        if (!player.Connection.LockstepClient)
        {
            var all = new List<byte>();
            foreach (var (effect, _, bytes) in effects)
            {
                all.AddRange(bytes);
                all.AddRange(InstanceProtocol.EnterWakeZone(effect));
            }
            if (actionHits is not null)
                foreach (var (_, bytes) in actionHits) all.AddRange(bytes);
            if (removeCorpse) all.AddRange(InstanceProtocol.RemoveObject(corpseId));
            if (all.Count == 0) return false;
            byte[] payload = [.. all];
            bool written = false;
            await Send(player, payload, "kill explosion", still: StillInArea, atGate: () =>
            {
                written = true;
                return payload;
            });
            return written;
        }
        // Each object by itself, as the separate sends this batch replaces did: a target another producer has already
        // removed (a second explosion's victim) drops only its own record. As prerequisites of the whole batch, one
        // such target dropped every other victim's life update, and those monsters stayed alive on the client.
        var output = player.Connection.WorldOutput;
        bool corpseBorn = removeCorpse && await output.AwaitBirths([output.PublishedObject(corpseId)]);
        bool playerBorn = actionHits is { Count: > 0 } && await output.AwaitBirths([output.PublishedObject(player.Id)]);
        var born = new HashSet<uint>();
        foreach (var (id, _, _) in hits)
            if (await output.AwaitBirths([output.PublishedObject(id)])) born.Add(id);
        return await SendWorldBatch(player, [], admission =>
        {
            var records = new List<OutputRecord>();
            foreach (var (effect, art, bytes) in effects)
            {
                var effectObject = admission.NewObject(effect);
                var create = bytes.ToArray();
                BinaryPrimitives.WriteUInt32BigEndian(create.AsSpan(6), uint.MaxValue);
                BinaryPrimitives.WriteUInt16BigEndian(create.AsSpan(10), 0);
                records.Add(OutputRecord.Create(effectObject, create,
                    $"0x02bb create effect 0x{effect:x} {art} at ({at.X}, {at.Y})"));
                records.Add(OutputRecord.AfterBirth(effectObject, WorldOrder.First, InstanceProtocol.EnterWakeZone(effect), null));
            }
            if (playerBorn && actionHits is not null)
            {
                var actor = player.Connection.WorldOutput.PublishedObject(player.Id);
                foreach (var (id, bytes) in actionHits)
                    if (born.Contains(id))
                        records.Add(OutputRecord.AfterBirth(actor, WorldOrder.First, bytes, null));
            }
            if (corpseBorn)
            {
                var corpse = player.Connection.WorldOutput.PublishedObject(corpseId);
                var remove = InstanceProtocol.RemoveObject(corpseId);
                BinaryPrimitives.WriteUInt32BigEndian(remove.AsSpan(6), uint.MaxValue);
                records.Add(OutputRecord.Remove(corpse, WorldOrder.Last, remove, corpseLog));
            }
            return new OutputBatch([.. records]);
        }, still: StillInArea);
    }
}
